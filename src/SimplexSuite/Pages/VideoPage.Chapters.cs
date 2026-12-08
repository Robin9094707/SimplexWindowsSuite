using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Video;
using Windows.ApplicationModel.DataTransfer;

namespace SimplexSuite.Pages;

/// <summary>Kapitelmarken: setzen, umbenennen, anspringen und als Kapitelliste kopieren.</summary>
public sealed partial class VideoPage
{
    private void AddChapterAtPlayhead()
    {
        if (Busy) return;
        PushUndo();
        var marker = _project.AddMarker(Timeline.Playhead);
        Timeline.Rebuild();
        MarkDirty();
        Ui.Success("Kapitelmarke gesetzt", $"{marker.Title} bei {TimeFormat.Format(marker.Time, false)}");
    }

    /// <summary>Kapitelliste im Format, das YouTube, Spotify und Podcast-Plattformen in Beschreibungen erkennen.</summary>
    internal static string ChapterList(VideoProject project)
    {
        var sb = new StringBuilder();
        foreach (var (time, title) in project.ChaptersFor(0, project.Duration))
            sb.Append(TimeFormat.Format(time, false)).Append(' ').AppendLine(title);
        return sb.ToString();
    }

    private async void Chapters_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        StopPlayback();
        bool changed = false;
        var list = new StackPanel { Spacing = 6 };
        var empty = new TextBlock
        {
            Text = "Noch keine Kapitel. Setze Marken hier am Abspielkopf oder während der Aufnahme mit Strg + Umschalt + M.",
            TextWrapping = TextWrapping.Wrap, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
        };
        void Build()
        {
            list.Children.Clear();
            if (_project.Markers.Count == 0) { list.Children.Add(empty); return; }
            foreach (var marker in _project.Markers.OrderBy(m => m.Time).ToArray())
            {
                var jump = new HyperlinkButton { Content = TimeFormat.Format(marker.Time, false), MinWidth = 72, Padding = new Thickness(4, 2, 4, 2) };
                ToolTipService.SetToolTip(jump, "Abspielkopf hierhin setzen");
                jump.Click += (_, _) => { Timeline.Playhead = marker.Time; Timeline.EnsurePlayheadVisible(); UpdateTime(); RequestFrame(); };
                var title = new TextBox { Text = marker.Title, MaxLength = 120 };
                title.LostFocus += (_, _) =>
                {
                    var text = title.Text.Trim();
                    if (text.Length == 0 || text == marker.Title) { title.Text = marker.Title; return; }
                    if (!changed) PushUndo();
                    changed = true;
                    marker.Title = text;
                };
                var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 } };
                ToolTipService.SetToolTip(remove, "Kapitelmarke entfernen");
                remove.Click += (_, _) =>
                {
                    if (!changed) PushUndo();
                    changed = true;
                    _project.Markers.Remove(marker);
                    Build();
                };
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(title, 1);
                Grid.SetColumn(remove, 2);
                row.Children.Add(jump);
                row.Children.Add(title);
                row.Children.Add(remove);
                list.Children.Add(row);
            }
        }
        Build();
        var add = new Button { Content = $"Marke am Abspielkopf ({TimeFormat.Format(Timeline.Playhead, false)})" };
        add.Click += (_, _) =>
        {
            if (!changed) PushUndo();
            changed = true;
            _project.AddMarker(Timeline.Playhead);
            Build();
        };
        var copy = new Button { Content = "Kapitelliste kopieren" };
        ToolTipService.SetToolTip(copy, "Für die Folgenbeschreibung bei YouTube, Spotify oder Apple Podcasts");
        copy.Click += (_, _) =>
        {
            var text = ChapterList(_project);
            if (text.Length == 0) return;
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Ui.Success("Kapitelliste kopiert", "In die Folgenbeschreibung einfügen.");
        };
        var content = new StackPanel
        {
            Spacing = 10, Width = 520,
            Children =
            {
                new TextBlock { Text = "Kapitel werden beim Export als MP3-, M4A- und MP4-Kapitel eingebettet. Ein Kapitel „Intro“ ab 00:00 wird automatisch ergänzt.",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") },
                new ScrollViewer { Content = list, MaxHeight = 360 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, copy } },
            },
        };
        await Ui.ShowDialogAsync(new ContentDialog { Title = "Kapitel", Content = content, CloseButtonText = "Fertig" });
        if (!changed) return;
        _project.Markers.Sort((a, b) => a.Time.CompareTo(b.Time));
        Timeline.Rebuild();
        MarkDirty();
    }
}
