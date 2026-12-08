using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Pages;

/// <summary>Feinschnitt mit einem Klick: lange Pausen kürzen und Füllwörter entfernen (wie in Descript).</summary>
public sealed partial class VideoPage
{
    private async void Cleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_podcast == null || Busy) return;
        if (!_project.Media.Any(m => m.PodcastTranscript?.Words.Count > 0))
        {
            if (await Ui.ConfirmAsync("Zuerst transkribieren", "Pausen und Füllwörter werden anhand des Transkripts gefunden. Jetzt transkribieren?", "Transkribieren"))
                PodcastTranscript_Click(this, new RoutedEventArgs());
            return;
        }
        var pauseBox = new CheckBox { Content = "Lange Sprechpausen kürzen", IsChecked = true };
        var longer = new NumberBox { Header = "Pausen länger als (s)", Value = 1.5, Minimum = 0.5, Maximum = 10, SmallChange = 0.1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var keep = new NumberBox { Header = "kürzen auf (s)", Value = 0.6, Minimum = 0.1, Maximum = 3, SmallChange = 0.1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var fillerBox = new CheckBox { Content = "Füllwörter entfernen", IsChecked = true };
        var fillers = new TextBox { Header = "Füllwörter (mit Komma getrennt)", Text = AppSettings.Current.FillerWords, AcceptsReturn = false };
        var gentle = new CheckBox { Content = "Harte Schnitte vermeiden (Füllwörter, die direkt an Wörtern hängen, bleiben)", IsChecked = true };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") };
        IReadOnlyList<CleanupCut> found = Array.Empty<CleanupCut>();

        void Analyze()
        {
            double minimum = double.IsNaN(longer.Value) ? 1.5 : longer.Value, rest = double.IsNaN(keep.Value) ? 0.6 : keep.Value;
            var pauses = pauseBox.IsChecked == true ? PodcastCleanup.FindPauses(_project, minimum, rest) : Array.Empty<CleanupCut>();
            var words = fillerBox.IsChecked == true
                ? PodcastCleanup.FindFillers(_project, fillers.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), gentle.IsChecked == true)
                : Array.Empty<CleanupCut>();
            found = pauses.Concat(words).ToArray();
            double saved = found.Sum(c => c.Length);
            summary.Text = found.Count == 0 ? "Nichts gefunden – die Folge ist schon schön straff."
                : $"{pauses.Count} Pausen und {words.Count} Füllwörter · Folge wird {TimeFormat.Format(saved, false)} kürzer";
            var common = words.GroupBy(w => w.Label).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key} ×{g.Count()}");
            details.Text = words.Count > 0 ? "Häufigste Füllwörter: " + string.Join(", ", common) : "";
            longer.IsEnabled = keep.IsEnabled = pauseBox.IsChecked == true;
            fillers.IsEnabled = gentle.IsEnabled = fillerBox.IsChecked == true;
        }
        foreach (var box in new[] { pauseBox, fillerBox, gentle }) box.Click += (_, _) => Analyze();
        longer.ValueChanged += (_, _) => Analyze();
        keep.ValueChanged += (_, _) => Analyze();
        fillers.LostFocus += (_, _) => Analyze();
        Analyze();

        var numbers = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        Grid.SetColumn(keep, 1);
        numbers.Children.Add(longer);
        numbers.Children.Add(keep);
        var dialog = new ContentDialog
        {
            Title = "Pausen & Füllwörter",
            Content = new StackPanel
            {
                Spacing = 10, Width = 460,
                Children =
                {
                    new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
                        Text = "Geschnitten wird auf allen Spuren gleichzeitig und nur dort, wo gerade niemand anderes spricht. Mit Strg + Z ist alles rückgängig zu machen." },
                    pauseBox, numbers, fillerBox, fillers, gentle, summary, details,
                },
            },
            PrimaryButtonText = "Schneiden", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.Primary,
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        Analyze();
        if (found.Count == 0) return;
        if (fillers.Text.Trim() != AppSettings.Current.FillerWords)
        {
            AppSettings.Current.FillerWords = fillers.Text.Trim();
            AppSettings.Current.Save();
        }
        if (_project.Tracks.Any(t => t.Locked && t.Clips.Count > 0))
        {
            App.MainWindow?.ShowError("Spur ist gesperrt", "Entsperre die Spuren vor dem Feinschnitt – er schneidet alle Spuren gleichzeitig.");
            return;
        }
        PushUndo();
        double removed = PodcastCleanup.Apply(_podcast, found);
        Timeline.Select(null);
        Timeline.Rebuild();
        MarkDirty();
        RequestFrame();
        Ui.Success("Feinschnitt fertig", $"{found.Count} Stellen geschnitten · {TimeFormat.Format(removed, false)} kürzer. Strg + Z macht es rückgängig.");
    }
}
