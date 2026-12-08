using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

/// <summary>Optionaler KI-Assistent: benennt Spuren, Aufnahmen und Kapitel, schlägt Titel und Shownotes vor, fasst zusammen.</summary>
public sealed partial class VideoPage
{
    private sealed record AiPlan(bool Tracks, bool Takes, bool Chapters, bool Episode, bool Summary);

    /// <summary>Alles, was die KI vorgeschlagen hat – vor dem Übernehmen bearbeitbar.</summary>
    private sealed class AiSuggestions
    {
        public List<(Track Track, string Name)> Tracks { get; } = new();
        public List<(Guid Session, double Start, string Name)> Takes { get; } = new();
        public List<(TimelineMarker Marker, string Name)> Chapters { get; } = new();
        public string? Title { get; set; }
        public string? Description { get; set; }
        public string? Summary { get; set; }
        public bool IsEmpty => Tracks.Count == 0 && Takes.Count == 0 && Chapters.Count == 0 && Title == null && Description == null && Summary == null;
    }

    private async void AiAssistant_Click(object sender, RoutedEventArgs e)
    {
        if (_podcast == null || Busy) return;
        if (!PodcastAiService.IsReady)
        {
            if (await Ui.ConfirmAsync("KI-Assistent einrichten",
                    "Wähle zuerst einen KI-Anbieter. Google Gemini, Groq, Mistral, OpenRouter und Cerebras haben kostenlose Tarife – du brauchst nur einen kostenlosen Schlüssel. " +
                    "Ollama läuft sogar komplett lokal.", "Zu den Einstellungen"))
                App.MainWindow?.Navigate("settings");
            return;
        }
        var lines = PodcastMedia.SpeakerLines(_project);
        if (lines.Count == 0)
        {
            if (await Ui.ConfirmAsync("Zuerst transkribieren", "Die KI arbeitet mit dem Transkript. Jetzt transkribieren?", "Transkribieren"))
                PodcastTranscript_Click(this, new RoutedEventArgs());
            return;
        }
        var provider = PodcastAiService.Current!;
        var tracks = new CheckBox { Content = "Mikrofonspuren nach den Sprechern benennen", IsChecked = true };
        var takes = new CheckBox { Content = "Aufnahmen (Takes) einen Titel geben", IsChecked = _podcast.Recordings.Count > 1 || _project.Media.Any(m => m.SessionId != null) };
        var chapters = new CheckBox { Content = $"Kapitelmarken benennen ({_project.Markers.Count})", IsChecked = _project.Markers.Count > 0, IsEnabled = _project.Markers.Count > 0 };
        var episode = new CheckBox { Content = "Folgentitel und Shownotes vorschlagen", IsChecked = true };
        var summary = new CheckBox { Content = "Zusammenfassung erstellen", IsChecked = string.IsNullOrWhiteSpace(_podcast.SummaryMarkdown) };
        var dialog = new ContentDialog
        {
            Title = "KI-Assistent",
            Content = new StackPanel
            {
                Spacing = 8, Width = 440,
                Children =
                {
                    new TextBlock { Text = $"{provider.Name} · {PodcastAiService.Model(provider)}", FontWeight = FontWeights.SemiBold },
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
                        Text = provider.Local ? "Läuft lokal mit Ollama – nichts verlässt den Rechner."
                            : $"Das Transkript ({lines.Count} Abschnitte) wird an {provider.Name} gesendet. Du siehst alle Vorschläge, bevor etwas geändert wird.",
                    },
                    tracks, takes, chapters, episode, summary,
                },
            },
            PrimaryButtonText = "Vorschläge holen", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.Primary,
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        var plan = new AiPlan(tracks.IsChecked == true, takes.IsChecked == true, chapters.IsChecked == true, episode.IsChecked == true, summary.IsChecked == true);
        if (plan == new AiPlan(false, false, false, false, false)) return;

        AiSuggestions? result = null;
        await RunBusyAsync($"{provider.Name} denkt nach …", async (progress, ct) =>
        {
            result = await AskAiAsync(plan, lines, progress, ct);
        });
        if (result == null) return;
        if (result.IsEmpty)
        {
            await Ui.InfoAsync("Keine Vorschläge", "Die KI hat keine verwertbaren Vorschläge geliefert. Probiere ein anderes Modell oder einen anderen Anbieter.");
            return;
        }
        if (await ReviewAsync(result) is { } accepted) ApplySuggestions(accepted, quiet: false);
    }

    private async Task<AiSuggestions> AskAiAsync(AiPlan plan, IReadOnlyList<SpeakerLine> lines, IProgress<double>? progress, CancellationToken ct)
    {
        var provider = PodcastAiService.Current ?? throw new InvalidOperationException("Kein KI-Anbieter gewählt.");
        var suggestions = new AiSuggestions();
        var trackItems = plan.Tracks ? PodcastAi.TrackItems(_project, lines) : Array.Empty<(Track, AiItem)>();
        var takeItems = plan.Takes ? PodcastAi.TakeItems(_project, lines) : Array.Empty<(Guid, AiItem)>();
        var chapterItems = plan.Chapters ? PodcastAi.ChapterItems(_project, lines) : Array.Empty<(TimelineMarker, AiItem)>();
        bool naming = trackItems.Count > 0 || takeItems.Count > 0 || chapterItems.Count > 0 || plan.Episode;
        int budget = PodcastAiService.InputBudget(provider);
        if (naming)
        {
            var request = new AiNamingRequest { Tracks = trackItems.Count > 0, Takes = takeItems.Count > 0, Chapters = chapterItems.Count > 0, Episode = plan.Episode };
            string transcript = plan.Episode ? PodcastAi.Transcript(lines, Math.Max(4000, budget / 2)) : "";
            var prompt = PodcastAi.NamingPrompt(request, transcript, trackItems.Select(t => t.Item2).ToArray(),
                takeItems.Select(t => t.Item2).ToArray(), chapterItems.Select(c => c.Item2).ToArray(), _podcast?.Name ?? "");
            var answer = PodcastAi.ParseNaming(await PodcastAiService.ChatAsync(prompt, true, 1800, ct));
            foreach (var (track, item) in trackItems)
                if (answer.Tracks.TryGetValue(item.Number, out var name) && name != track.Name) suggestions.Tracks.Add((track, name));
            foreach (var (session, item) in takeItems)
                if (answer.Takes.TryGetValue(item.Number, out var name)) suggestions.Takes.Add((session, item.Start, name));
            foreach (var (marker, item) in chapterItems)
                if (answer.Chapters.TryGetValue(item.Number, out var name) && name != marker.Title) suggestions.Chapters.Add((marker, name));
            suggestions.Title = answer.Title;
            suggestions.Description = answer.Description;
        }
        progress?.Report(plan.Summary ? 0.5 : 1);
        if (plan.Summary) suggestions.Summary = await PodcastAiService.SummarizeAsync(lines, Array.Empty<string>(), ct);
        progress?.Report(1);
        return suggestions;
    }

    /// <summary>Alle Vorschläge mit Häkchen und editierbarem Text; nur Angehakte werden übernommen.</summary>
    private async Task<AiSuggestions?> ReviewAsync(AiSuggestions s)
    {
        var panel = new StackPanel { Spacing = 8, Width = 520 };
        var apply = new List<Action<AiSuggestions>>();
        void Section(string text) => panel.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        (CheckBox, TextBox) Row(string label, string value, bool multiline = false)
        {
            var check = new CheckBox { IsChecked = true, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 22, 0, 0) };
            var box = new TextBox { Header = label, Text = value, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxHeight = multiline ? 200 : double.PositiveInfinity };
            var grid = new Grid { ColumnSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(box, 1);
            grid.Children.Add(check);
            grid.Children.Add(box);
            panel.Children.Add(grid);
            return (check, box);
        }
        if (s.Tracks.Count > 0)
        {
            Section("Spuren");
            foreach (var (track, name) in s.Tracks)
            {
                var (check, box) = Row($"bisher „{track.Name}“", name);
                apply.Add(r => { if (check.IsChecked == true && box.Text.Trim().Length > 0) r.Tracks.Add((track, box.Text.Trim())); });
            }
        }
        if (s.Takes.Count > 0)
        {
            Section("Aufnahmen");
            foreach (var (session, start, name) in s.Takes)
            {
                var (check, box) = Row($"Aufnahme ab {TimeFormat.Format(start, false)}", name);
                apply.Add(r => { if (check.IsChecked == true && box.Text.Trim().Length > 0) r.Takes.Add((session, start, box.Text.Trim())); });
            }
        }
        if (s.Chapters.Count > 0)
        {
            Section("Kapitel");
            foreach (var (marker, name) in s.Chapters)
            {
                var (check, box) = Row($"{TimeFormat.Format(marker.Time, false)} · bisher „{marker.Title}“", name);
                apply.Add(r => { if (check.IsChecked == true && box.Text.Trim().Length > 0) r.Chapters.Add((marker, box.Text.Trim())); });
            }
        }
        if (s.Title != null || s.Description != null)
        {
            Section("Folge");
            if (s.Title != null)
            {
                var (check, box) = Row("Titel", s.Title);
                apply.Add(r => { if (check.IsChecked == true && box.Text.Trim().Length > 0) r.Title = box.Text.Trim(); });
            }
            if (s.Description != null)
            {
                var (check, box) = Row("Shownotes / Beschreibung", s.Description, multiline: true);
                apply.Add(r => { if (check.IsChecked == true && box.Text.Trim().Length > 0) r.Description = box.Text.Trim(); });
            }
        }
        if (s.Summary != null)
        {
            Section("Zusammenfassung");
            var (check, box) = Row("Markdown", s.Summary, multiline: true);
            apply.Add(r => { if (check.IsChecked == true && box.Text.Trim().Length > 0) r.Summary = box.Text.Trim(); });
        }
        var dialog = new ContentDialog
        {
            Title = "Vorschläge der KI",
            Content = new ScrollViewer { Content = panel, MaxHeight = 540, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = "Übernehmen", CloseButtonText = "Verwerfen", DefaultButton = ContentDialogButton.Primary,
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return null;
        var accepted = new AiSuggestions();
        foreach (var action in apply) action(accepted);
        return accepted;
    }

    private void ApplySuggestions(AiSuggestions s, bool quiet)
    {
        if (_podcast == null || s.IsEmpty) return;
        PushUndo();
        foreach (var (track, name) in s.Tracks)
        {
            string previous = track.Name;
            track.Name = name;
            foreach (var clip in track.Clips)
            {
                if (_project.FindMedia(clip.MediaId) is { Speaker: not null } media && media.Speaker == previous) media.Speaker = name;
                if (clip.Name == previous) clip.Name = name;
            }
        }
        foreach (var (session, _, name) in s.Takes)
        {
            foreach (var track in _project.Tracks)
                foreach (var clip in track.Clips)
                    if (_project.FindMedia(clip.MediaId)?.SessionId == session)
                    {
                        string speaker = _project.FindMedia(clip.MediaId)?.Speaker ?? track.Name;
                        clip.Name = $"{speaker} · {name}";
                    }
            int index = _podcast.Recordings.FindIndex(r => r.Id == session);
            if (index >= 0) _podcast.Recordings[index] = _podcast.Recordings[index] with { Title = name };
        }
        foreach (var (marker, name) in s.Chapters) marker.Title = name;
        if (s.Title != null || s.Description != null)
        {
            var episode = _podcast.Episode?.Clone() ?? new EpisodeMetadata { Artist = _podcast.Host };
            if (s.Title != null) episode.Title = s.Title;
            if (s.Description != null) episode.Description = s.Description;
            _podcast.Episode = episode;
        }
        if (s.Summary != null) _podcast.SummaryMarkdown = s.Summary;
        Timeline.Rebuild();
        RefreshTranscriptPane();
        BuildInspector();
        MarkDirty();
        FlushManagedProject();
        int count = s.Tracks.Count + s.Takes.Count + s.Chapters.Count + (s.Title != null ? 1 : 0) + (s.Description != null ? 1 : 0) + (s.Summary != null ? 1 : 0);
        Ui.Success(quiet ? "Automatisch benannt" : "KI-Vorschläge übernommen", $"{count} Änderungen. Strg + Z macht sie rückgängig.");
    }

    /// <summary>Nach einer fertigen Transkription: Spuren, Aufnahmen und Kapitel still benennen (wenn in den Einstellungen gewünscht).</summary>
    internal async void AutoNameAfterTranscription(Guid projectId)
    {
        if (!AppSettings.Current.AiAutoName || !PodcastAiService.IsReady || _podcast?.Id != projectId || Busy) return;
        var lines = PodcastMedia.SpeakerLines(_project);
        if (lines.Count == 0) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var suggestions = await AskAiAsync(new AiPlan(true, true, _project.Markers.Count > 0, false, false), lines, null, timeout.Token);
            if (_podcast?.Id != projectId || Busy) return;
            ApplySuggestions(suggestions, quiet: true);
        }
        catch (Exception ex) { App.MainWindow?.ShowError("Automatisch benennen", ex.Message); }
    }
}
