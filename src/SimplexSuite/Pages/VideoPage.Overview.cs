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
            ? "Erstelle über „Transkript“ ein lokales Transkript."
            : "Wort anklicken. Umschalt + Klick erweitert die Auswahl.";
        _anchorWord = null;
        _wordSpan = null;
        CutWordsButton.IsEnabled = false;
        WordSelectionText.Text = "";
        ShowWords(null);
        FollowTranscript(Timeline.Playhead);
    }

    private void FollowTranscript(double time)
    {
        if (TranscriptPane.Visibility != Visibility.Visible || _overviewLines.Count == 0) return;
        int low = 0, high = _overviewLines.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_overviewLines[mid].Start <= time) low = mid + 1; else high = mid;
        }
        if (low == 0) return;
        int index = low - 1;
        var line = _overviewLines[index];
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
                if (!extend || _anchorWord == null) _anchorWord = word;
                _wordSpan = (Math.Min(word.Start, _anchorWord.Start), Math.Max(word.End, _anchorWord.End));
                WordSelectionText.Text = $"{TimeFormat.Format(_wordSpan.Value.Start)} – {TimeFormat.Format(_wordSpan.Value.End)}";
                CutWordsButton.IsEnabled = true;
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
        var preview = new ContentDialog
        {
            Title = "Podcast-Zusammenfassung",
            Content = new ScrollViewer { Content = formatted, MaxHeight = 440 },
            PrimaryButtonText = project.CloudEnabled ? "Mit OpenAI aktualisieren" : "",
            SecondaryButtonText = project.SummaryMarkdown != null ? "Zusammenfassung löschen" : "",
            CloseButtonText = "Schließen",
        };
        var answer = await Ui.ShowDialogAsync(preview);
        if (answer == ContentDialogResult.Secondary)
        {
            if (await Ui.ConfirmAsync("Zusammenfassung löschen?", "Der gespeicherte Text wird aus dem Projekt entfernt.", "Löschen"))
            {
                project.SummaryMarkdown = null;
                FlushManagedProject();
            }
            return;
        }
        if (answer != ContentDialogResult.Primary) return;
        if (_overviewLines.Count == 0)
        {
            await Ui.InfoAsync("Transkript fehlt", "Erstelle zuerst das lokale Transkript der Folge.");
            return;
        }
        if (!await Ui.ConfirmAsync("Transkript an OpenAI senden?", "GPT-6 Luna erhält dafür den Text mit Sprecherbezeichnungen und Zeitmarken. Audio bleibt lokal.", "Zusammenfassen")) return;
        await RunBusyAsync("Podcast wird zusammengefasst", async (progress, ct) =>
        {
            project.SummaryMarkdown = await PodcastOpenAi.SummarizeAsync(OpenAiKey.Require(), _overviewLines.Select(l => l.Display), ct);
            if (!FlushManagedProject()) throw new IOException("Die Zusammenfassung konnte nicht gespeichert werden.");
            progress.Report(1);
            await Ui.ShowDialogAsync(new ContentDialog { Title = "Podcast-Zusammenfassung",
                Content = new ScrollViewer { Content = FormattedSummary(project.SummaryMarkdown), MaxHeight = 480 }, CloseButtonText = "Schließen" });
        });
    }
}
