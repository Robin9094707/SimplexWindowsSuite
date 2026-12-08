using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;
using Windows.System;
using Windows.UI.Core;

namespace SimplexSuite.Pages;

public sealed partial class VideoPage
{
    private IReadOnlyList<SpeakerLine> _overviewLines = Array.Empty<SpeakerLine>();
    private readonly List<Hyperlink> _wordLinks = new();
    private SpeakerLine? _shownLine;
    private TranscriptWord? _anchorWord;
    private SpeakerLine? _selectedWordsLine;
    private (double Start, double End)? _wordSpan;
    private bool _syncOverview;
    private int _activeWord = -1;
    private readonly SolidColorBrush _highlightWord = new(Windows.UI.Color.FromArgb(255, 246, 191, 61));

    private void SetOverview(bool overview)
    {
        TranscriptPane.Visibility = overview ? Visibility.Visible : Visibility.Collapsed;
        InspectorScroll.Visibility = overview ? Visibility.Collapsed : Visibility.Visible;
        if (overview) FollowTranscript(Timeline.Playhead);
    }

    private void ShowOverview_Click(object sender, RoutedEventArgs e) => SetOverview(true);
    private void ShowInspector_Click(object sender, RoutedEventArgs e) => SetOverview(false);
    private void FocusClip_Click(object sender, RoutedEventArgs e) => Timeline.FocusSelection();

    private void RefreshTranscriptPane()
    {
        _overviewLines = PodcastMedia.SpeakerLines(_project);
        _syncOverview = true;
        TranscriptList.ItemsSource = _overviewLines.Select(line => line.Display).ToArray();
        _syncOverview = false;
        CaptionsBox.IsChecked = _project.PodcastKaraoke;
        TranscriptHint.Text = _overviewLines.Count == 0
            ? "Erstelle über „Transkript“ ein Transkript für diese Folge."
            : _overviewLines.Any(l => l.SegmentTiming)
                ? "Abschnitte anklicken. Genaue Wortauswahl benötigt Wortzeitmarken."
                : "Wort anklicken. Umschalt + Klick erweitert die Auswahl.";
        _anchorWord = null;
        _wordSpan = null;
        CutWordsButton.IsEnabled = ReplaceSpeechButton.IsEnabled = false;
        _selectedWordsLine = null;
        WordSelectionText.Text = "";
        ShowWords(null);
        FollowTranscript(Timeline.Playhead);
    }

    private void FollowTranscript(double time)
    {
        if (TranscriptPane.Visibility != Visibility.Visible) return;
        if (_overviewLines.Count == 0)
        {
            NowSpeaking.Text = "";
            return;
        }
        int low = 0, high = _overviewLines.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_overviewLines[mid].Start <= time) low = mid + 1; else high = mid;
        }
        if (low == 0)
        {
            NowSpeaking.Text = "Sprechpause";
            return;
        }
        int index = low - 1;
        var line = _overviewLines[index];
        NowSpeaking.Text = time <= line.End ? $"Gerade spricht: {line.Speaker}" : "Sprechpause";
        if (!ReferenceEquals(line, _shownLine))
        {
            _syncOverview = true;
            TranscriptList.SelectedIndex = index;
            TranscriptList.ScrollIntoView(TranscriptList.SelectedItem);
            _syncOverview = false;
            ShowWords(line);
        }
        int active = -1;
        for (int i = 0; i < line.Words.Count; i++)
            if (line.Words[i].Start <= time && time < line.Words[i].End) active = i;
        if (active == _activeWord) return;
        if (_activeWord >= 0) _wordLinks[_activeWord].Foreground = Ui.ThemeBrush("TextFillColorPrimaryBrush");
        if (active >= 0) _wordLinks[active].Foreground = _highlightWord;
        _activeWord = active;
    }

    private void TranscriptLine_Changed(object sender, SelectionChangedEventArgs e)
    {
        int index = TranscriptList.SelectedIndex;
        if (_syncOverview || index < 0 || index >= _overviewLines.Count || Busy) return;
        var line = _overviewLines[index];
        ShowWords(line);
        SeekTo(line.Start);
    }

    private void ShowWords(SpeakerLine? line)
    {
        _shownLine = line;
        _activeWord = -1;
        _wordLinks.Clear();
        TranscriptWords.Blocks.Clear();
        if (line == null) return;
        var paragraph = new Paragraph();
        foreach (var word in line.Words)
        {
            var link = new Hyperlink { Foreground = Ui.ThemeBrush("TextFillColorPrimaryBrush") };
            link.Inlines.Add(new Run { Text = word.Text });
            link.Click += (_, _) =>
            {
                if (Busy) return;
                bool extend = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
                if (!extend || _anchorWord == null || _selectedWordsLine != line) _anchorWord = word;
                _selectedWordsLine = line;
                _wordSpan = (Math.Min(word.Start, _anchorWord.Start), Math.Max(word.End, _anchorWord.End));
                WordSelectionText.Text = $"{TimeFormat.Format(_wordSpan.Value.Start)} – {TimeFormat.Format(_wordSpan.Value.End)}";
                CutWordsButton.IsEnabled = ReplaceSpeechButton.IsEnabled = true;
                SeekTo(word.Start);
            };
            paragraph.Inlines.Add(link);
            paragraph.Inlines.Add(new Run { Text = " " });
            _wordLinks.Add(link);
        }
        TranscriptWords.Blocks.Add(paragraph);
    }

    private void SeekTo(double at)
    {
        StopPlayback();
        Timeline.Playhead = at;
        Timeline.EnsurePlayheadVisible();
        UpdateTime();
        FollowTranscript(at);
        RequestFrame();
    }

    private async void CutWords_Click(object sender, RoutedEventArgs e)
    {
        if (!Busy && _wordSpan is { } span) await ConfirmCutAsync(span.Start, span.End, "Ausgewählte Wörter aus der Folge schneiden?");
    }

    private async Task ConfirmCutAsync(double from, double to, string title)
    {
        if (_podcast == null || Busy || to <= from) return;
        if (await Ui.ConfirmAsync(title,
            $"{TimeFormat.Format(from)} bis {TimeFormat.Format(to)} wird auf allen Spuren entfernt. Die Lücke wird geschlossen.", "Schneiden"))
            ApplyRangeCut(from, to, 0.018);
    }

    private void ApplyRangeCut(double from, double to, double fade)
    {
        if (_podcast == null) return;
        if (_project.Tracks.Any(t => t.Locked && t.Clips.Any(c => c.End > from)))
        {
            App.MainWindow?.ShowError("Spur ist gesperrt", "Entsperre die betroffenen Spuren vor einem synchronen Schnitt.");
            return;
        }
        try
        {
            PushUndo();
            _podcast.CutRange(from, to, fade);
            Timeline.Select(null);
            Timeline.ClearRange();
            Timeline.Playhead = from;
            Timeline.Rebuild();
            MarkDirty();
            RequestFrame();
        }
        catch (Exception ex) { Ui.Error("Bereich schneiden", ex); }
    }

    private void Captions_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        PushUndo();
        _project.PodcastKaraoke = CaptionsBox.IsChecked == true;
        MarkDirty();
        RequestFrame();
    }

    private static RichTextBlock FormattedSummary(string markdown)
    {
        var block = new RichTextBlock { IsTextSelectionEnabled = true };
        PodcastMarkdown.Render(block, markdown);
        return block;
    }

    private async void Summary_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || _podcast is not { } project) return;
        var formatted = new RichTextBlock { IsTextSelectionEnabled = true };
        PodcastMarkdown.Render(formatted, project.SummaryMarkdown ?? "Für diese Folge ist noch keine Zusammenfassung gespeichert.");
        var actions = new ComboBox { Header = "Aktion", HorizontalAlignment = HorizontalAlignment.Stretch };
        actions.Items.Add(AppSettings.Current.LocalSummaryModel is { Length: > 0 } model ? $"Lokal · {model}" : "Lokal · wichtige Wortbeiträge");
        string? aiAction = PodcastAiService.IsReady ? $"KI · {PodcastAiService.Current!.Name}" : null;
        if (aiAction != null) actions.Items.Add(aiAction);
        if (project.CloudEnabled) actions.Items.Add("Mit OpenAI zusammenfassen");
        if (project.SummaryMarkdown != null) actions.Items.Add("Gespeicherte Zusammenfassung exportieren");
        actions.SelectedIndex = 0;
        var preview = new ContentDialog
        {
            Title = "Podcast-Zusammenfassung",
            Content = new StackPanel { Spacing = 10, Children = {
                new ScrollViewer { Content = formatted, MaxHeight = 370 }, actions } },
            PrimaryButtonText = "Ausführen", CloseButtonText = "Schließen",
        };
        if (await Ui.ShowDialogAsync(preview) != ContentDialogResult.Primary) return;
        if (actions.SelectedItem is "Gespeicherte Zusammenfassung exportieren")
        {
            await ExportSummaryAsync(project);
            return;
        }
        var entries = _overviewLines.Select(l => l.Display).ToArray();
        if (entries.Length == 0 && !string.IsNullOrWhiteSpace(project.LastLiveTranscript))
            entries = project.LastLiveTranscript.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length == 0)
        {
            await Ui.InfoAsync("Transkript fehlt", "Erstelle zuerst das Transkript der Folge.");
            return;
        }
        bool cloud = actions.SelectedItem is "Mit OpenAI zusammenfassen";
        bool ai = aiAction != null && Equals(actions.SelectedItem, aiAction);
        if (cloud && !await Ui.ConfirmAsync("Transkript an OpenAI senden?",
            "OpenAI erhält den Text mit Sprecherbezeichnungen und Zeitmarken.", "Zusammenfassen")) return;
        var lines = _overviewLines;
        await RunBusyAsync("Podcast wird zusammengefasst", async (progress, ct) =>
        {
            var next = ai ? await PodcastAiService.SummarizeAsync(lines, entries, ct)
                : cloud ? await PodcastOpenAi.SummarizeAsync(OpenAiKey.Require(), entries, ct)
                : await LocalPodcastSummary.SummarizeAsync(entries, ct);
            var previous = project.SummaryMarkdown;
            project.SummaryMarkdown = next;
            if (!FlushManagedProject())
            {
                project.SummaryMarkdown = previous;
                throw new IOException("Die Zusammenfassung konnte nicht gespeichert werden.");
            }
            progress.Report(1);
            await Ui.ShowDialogAsync(new ContentDialog { Title = "Podcast-Zusammenfassung",
                Content = new ScrollViewer { Content = FormattedSummary(next), MaxHeight = 480 }, CloseButtonText = "Schließen" });
        });
    }

    private async Task ExportSummaryAsync(PodcastProject project)
    {
        if (project.SummaryMarkdown == null) return;
        try
        {
            var path = await Ui.PickSaveFileAsync(FileSafeName(project.Name) + "-Zusammenfassung", ("Text", ".txt"), ("Markdown", ".md"));
            if (path == null) return;
            var content = Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)
                ? System.Text.RegularExpressions.Regex.Replace(project.SummaryMarkdown, @"(?m)^#{1,6}\s+|\*\*|__", "")
                : project.SummaryMarkdown;
            await File.WriteAllTextAsync(path, content);
            Ui.Success("Zusammenfassung exportiert", Path.GetFileName(path));
        }
        catch (Exception ex) { Ui.Error("Zusammenfassung exportieren", ex); }
    }

    private async void ExportProtocol_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || _podcast is not { } episode) return;
        if (_overviewLines.Count == 0) { await Ui.InfoAsync("Protokoll", "Für diese Folge ist noch kein Transkript vorhanden."); return; }
        var filters = new List<(string Name, string? Speaker, Guid? Track)> { ("Komplette Folge", null, null) };
        filters.AddRange(_overviewLines.Select(x => x.Speaker).Distinct().Order().Select(name => ($"Sprecher · {name}", (string?)name, (Guid?)null)));
        filters.AddRange(_project.Tracks.Where(t => _overviewLines.Any(l => l.TrackId == t.Id))
            .Select(t => ($"Spur / Mikrofon · {t.Name}", (string?)null, (Guid?)t.Id)));
        var select = new ComboBox { Header = "Exportbereich", ItemsSource = filters.Select(f => f.Name).ToArray(), SelectedIndex = 0 };
        var summary = new CheckBox { Content = "Zusammenfassung anhängen", IsChecked = episode.SummaryMarkdown != null,
            IsEnabled = episode.SummaryMarkdown != null };
        select.SelectionChanged += (_, _) => summary.IsEnabled = select.SelectedIndex == 0 && episode.SummaryMarkdown != null;
        if (await Ui.ShowDialogAsync(new ContentDialog
        {
            Title = "Podcast-Protokoll exportieren",
            Content = new StackPanel { Spacing = 8, Children = { select, summary } },
            PrimaryButtonText = "Datei speichern …", CloseButtonText = "Abbrechen",
        }) != ContentDialogResult.Primary) return;
        try
        {
            var filter = filters[select.SelectedIndex];
            var path = await Ui.PickSaveFileAsync(FileSafeName(episode.Name) + "-Protokoll", ("Text", ".txt"), ("Markdown", ".md"));
            if (path == null) return;
            bool markdown = Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase);
            var contents = new System.Text.StringBuilder();
            contents.AppendLine((markdown ? "# " : "") + episode.Name).AppendLine(filter.Name).AppendLine();
            foreach (var line in _overviewLines.Where(l => (filter.Track == null || l.TrackId == filter.Track) &&
                (filter.Speaker == null || l.Speaker == filter.Speaker)))
                contents.AppendLine(line.Display).AppendLine();
            if (summary.IsChecked == true && filter.Speaker == null && filter.Track == null)
                contents.AppendLine(markdown ? "## Zusammenfassung" : "Zusammenfassung").AppendLine()
                    .AppendLine(markdown ? episode.SummaryMarkdown : System.Text.RegularExpressions.Regex.Replace(
                        episode.SummaryMarkdown ?? "", @"(?m)^#{1,6}\s+|\*\*|__", ""));
            await File.WriteAllTextAsync(path, contents.ToString());
            Ui.Success("Protokoll exportiert", Path.GetFileName(path));
        }
        catch (Exception ex) { Ui.Error("Protokoll exportieren", ex); }

    }

    private async void DeleteSummary_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || _podcast is not { SummaryMarkdown: not null } episode) return;
        if (!await Ui.ConfirmAsync("Zusammenfassung löschen?", "Der gespeicherte Text wird aus dem Projekt entfernt.", "Löschen")) return;
        episode.SummaryMarkdown = null;
        FlushManagedProject();
    }

}
