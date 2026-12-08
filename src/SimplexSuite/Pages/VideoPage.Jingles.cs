using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Controls;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Pages;

/// <summary>Intro und Outro des Projekts in die geöffnete Folge setzen, anpassen oder entfernen.</summary>
public sealed partial class VideoPage
{
    private async void Jingles_Click(object sender, RoutedEventArgs e)
    {
        if (_podcast == null || _store == null || Busy) return;
        var studio = App.MainWindow?.Studio;
        var show = ShowOfEpisode;
        bool present = PodcastJingles.HasJingles(_podcast);
        if (show == null)
        {
            await Ui.InfoAsync("Intro & Outro",
                "Diese Folge gehört zu keinem Projekt. Lege im Studio ein Projekt an (z. B. „Lass mal quatschen Podcast“), hinterlege dort Intro und Outro " +
                "und verschiebe die Folge hinein. Einzelne Sounds kannst du jederzeit über „Sound“ am Abspielkopf einfügen.");
            return;
        }

        // Jingles direkt für diese Folge anpassen – Änderungen gelten auf Wunsch fürs ganze Projekt.
        string directory = _store.ShowDirectory(show.Id);
        using var intro = new JingleEditor(show.Jingles.Intro, false, directory);
        using var outro = new JingleEditor(show.Jingles.Outro, true, directory);
        var remember = new CheckBox { Content = $"Auch als Standard für das Projekt „{show.Name}“ speichern", IsChecked = true };
        var pivot = new Pivot();
        pivot.Items.Add(new PivotItem { Header = "Intro", Content = new ScrollViewer { Content = intro, MaxHeight = 430, Padding = new Thickness(0, 8, 14, 8) } });
        pivot.Items.Add(new PivotItem { Header = "Outro", Content = new ScrollViewer { Content = outro, MaxHeight = 430, Padding = new Thickness(0, 8, 14, 8) } });
        var dialog = new ContentDialog
        {
            Title = "Intro & Outro",
            Content = new StackPanel
            {
                Width = 560, Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
                        Text = present
                            ? "Die Folge hat schon Intro/Outro. „Übernehmen“ ersetzt sie und schiebt die Aufnahmen passend. Strg + Z macht es rückgängig."
                            : "Das Intro kommt an den Anfang, die Aufnahmen rücken nach hinten (oder beginnen schon darunter). Das Outro kommt ans Ende. Strg + Z macht es rückgängig.",
                    },
                    pivot, remember,
                },
            },
            PrimaryButtonText = "Übernehmen", SecondaryButtonText = present ? "Entfernen" : "", CloseButtonText = "Abbrechen",
            DefaultButton = ContentDialogButton.Primary,
        };
        var choice = await Ui.ShowDialogAsync(dialog);
        if (choice == ContentDialogResult.None) return;
        if (_project.Tracks.Any(t => t.Locked && t.Clips.Count > 0))
        {
            App.MainWindow?.ShowError("Spur ist gesperrt", "Entsperre die Spuren – Intro und Outro verschieben alle Aufnahmen.");
            return;
        }
        PushUndo();
        if (choice == ContentDialogResult.Secondary)
        {
            PodcastJingles.Remove(_podcast);
            AfterJingles("Intro & Outro entfernt", "Die Aufnahmen beginnen wieder am Anfang.");
            return;
        }
        var jingles = new ShowJingles { Intro = intro.Result, Outro = outro.Result, AutoApply = show.Jingles.AutoApply };
        if (remember.IsChecked == true && studio != null)
        {
            show.Jingles = jingles;
            studio.SaveStudioPreferences();
        }
        var result = PodcastJingles.Apply(_podcast, jingles);
        if (!result.Intro && !result.Outro)
        {
            AfterJingles("Keine Jingles gesetzt", "Wähle im Intro- oder Outro-Reiter eine Datei und schalte sie auf „Aktiv“.");
            return;
        }
        AfterJingles("Intro & Outro gesetzt",
            (result.Intro ? $"Aufnahmen beginnen bei {PodcastAi.FormatNumber(result.Shift)} s. " : "") + "Die Jingle-Clips liegen auf der Spur „Intro & Outro“ und lassen sich frei bearbeiten.");
    }

    private void AfterJingles(string title, string message)
    {
        Timeline.Select(null);
        Timeline.Rebuild();
        RebuildMediaList();
        MarkDirty();
        UpdateTime();
        RequestFrame();
        _ = LoadPreviewsAsync(_project, _project.Media.ToArray());
        Ui.Success(title, message);
    }
}
