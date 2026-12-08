using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Core.Video;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

public sealed partial class VideoPage
{
    private async void CutRange_Click(object sender, RoutedEventArgs e)
    {
        if (_podcast == null || _project.Duration <= 0 || Busy) return;
        var start = new TextBox { Header = "Von (mm:ss,mmm)", Text = TimeFormat.Format(Timeline.Range?.Start ?? Math.Max(0, Timeline.Playhead)) };
        var end = new TextBox { Header = "Bis (mm:ss,mmm)", Text = TimeFormat.Format(Timeline.Range?.End ?? Math.Min(_project.Duration, Timeline.Playhead + 2)) };
        var fade = new NumberBox { Header = "Weicher Übergang in Millisekunden", Value = 35, Minimum = 0, Maximum = 500, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var dialog = new ContentDialog
        {
            Title = "Bereich aus allen Spuren schneiden",
            Content = new StackPanel { Spacing = 10, Children = { start, end, fade } },
            PrimaryButtonText = "Schneiden", CloseButtonText = "Abbrechen",
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        try
        {
            if (!TimeFormat.TryParse(start.Text, out double from) || !TimeFormat.TryParse(end.Text, out double to) ||
                !double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to <= from || to > _project.Duration + 0.001)
                throw new ArgumentException("Gib einen Zeitraum innerhalb der Folge an.");
            ApplyRangeCut(from, Math.Min(to, _project.Duration), Math.Clamp(double.IsFinite(fade.Value) ? fade.Value : 35, 0, 500) / 1000);
        }
        catch (Exception ex) { Ui.Error("Bereich schneiden", ex); }
    }

    private async void InsertSound_Click(object sender, RoutedEventArgs e)
    {
        if (_podcast == null || _store == null || Busy) return;
        var file = await Ui.PickOpenFileAsync(".wav", ".mp3", ".flac", ".m4a", ".aac", ".opus", ".ogg");
        if (file == null) return;
        await RunBusyAsync("Sound einfügen", async (progress, ct) =>
        {
            var info = await MediaProbe.ProbeAsync(file, ct);
            if (!info.HasAudio || info.Duration <= 0) throw new InvalidDataException("Diese Datei enthält keinen lesbaren Ton.");
            var copy = _store.NewMedia(_podcast.Id, Path.GetExtension(file));
            try
            {
                await using var source = File.OpenRead(file);
                await using var target = File.Create(copy);
                await source.CopyToAsync(target, ct);
            }
            catch { File.Delete(copy); throw; }
            PushUndo();
            var clip = _podcast.AddMedia(_podcast.TrackFor("sounds", "Soundeffekte", TrackKind.Audio),
                copy, Path.GetFileNameWithoutExtension(file), info, Timeline.Playhead);
            Timeline.Rebuild();
            Timeline.Select(clip.Id);
            MarkDirty();
            RebuildMediaList();
            _ = LoadPreviewsAsync(_project, new[] { _project.FindMedia(clip.MediaId)! });
            RequestFrame();
            progress.Report(1);
        });
    }

    private async void ExportTrack_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var tracks = _project.Tracks.Where(t => t.Kind != TrackKind.Text &&
            t.Clips.Any(c => _project.FindMedia(c.MediaId)?.HasAudio == true)).ToArray();
        if (tracks.Length == 0) { await Ui.InfoAsync("Spur exportieren", "Die Timeline hat noch keine Audiospuren."); return; }
        var box = new ComboBox
        {
            Header = "Spur",
            ItemsSource = tracks.Select(t => t.Name).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(tracks, Timeline.SelectedTrack)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var dialog = new ContentDialog { Title = "Einzelspur als WAV", Content = box, PrimaryButtonText = "Datei speichern …", CloseButtonText = "Abbrechen" };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary || box.SelectedIndex < 0) return;
        var path = await Ui.PickSaveFileAsync(FileSafeName(tracks[box.SelectedIndex].Name), ("WAV · 24 Bit / 48 kHz", ".wav"));
        if (path == null) return;
        var snapshot = _project.DeepClone();
        var id = tracks[box.SelectedIndex].Id;
        // The episode's full length is maintained so stems can be aligned at 00:00.
        foreach (var t in snapshot.Tracks) t.Muted = t.Id != id;
        await RunBusyAsync("Einzelspur exportieren", (p, ct) =>
            Task.Run(() => RenderGraphBuilder.ExportAsync(snapshot, new ExportSettings { Container = "wav" }, path, p, ct), ct));
    }

    private async void PodcastTranscript_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (_project.Duration <= 0) { await Ui.InfoAsync("Transkript", "Nimm zuerst Ton auf oder importiere eine OBS-Datei."); return; }
        var candidates = _project.Tracks.Where(t => t.Kind != TrackKind.Text &&
            t.Clips.Any(c => _project.FindMedia(c.MediaId)?.HasAudio == true)).ToArray();
        if (candidates.Length == 0) { await Ui.InfoAsync("Transkript", "Das Projekt enthält keine Audiospuren."); return; }
        var filter = new ComboBox
        {
            Header = "Spur", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Alle Sprachspuren" }.Concat(candidates.Select(t => t.Name)).ToArray(),
            SelectedIndex = Timeline.SelectedTrack?.PodcastKey != "sounds" ? Array.IndexOf(candidates, Timeline.SelectedTrack) + 1 : 0,
        };
        var method = new ComboBox
        {
            Header = "Transkriptionsdienst", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = _podcast?.CloudEnabled == true ? new[] { "Lokales Whisper", PodcastOpenAi.FileModel(_podcast.CloudTranscriptionModel).Label } : new[] { "Lokales Whisper" },
            SelectedIndex = _podcast?.CloudEnabled == true && _podcast.EffectiveFinalProvider == "cloud" ? 1 : 0,
        };
        var dialog = new ContentDialog
        {
            Title = "Podcast-Transkript",
            Content = new StackPanel { Spacing = 8, Children = { filter, method } },
            PrimaryButtonText = "Transkribieren", SecondaryButtonText = "Anzeigen",
            CloseButtonText = "Abbrechen",
        };
        var answer = await Ui.ShowDialogAsync(dialog);
        if (answer == ContentDialogResult.None) return;
        var selected = filter.SelectedIndex > 0 ? candidates[filter.SelectedIndex - 1] : null;
        if (answer == ContentDialogResult.Secondary) { await ViewTranscriptAsync(selected); return; }

        bool cloud = method.SelectedIndex == 1;
        string? key = null;
        string cloudModel = PodcastOpenAi.FileModel(_podcast?.CloudTranscriptionModel ?? "").Id;
        if (cloud)
        {
            if (!await Ui.ConfirmAsync("Audiospur an OpenAI senden?", "Die gewählten Audiodateien werden nach Sprachspuren getrennt verarbeitet. Abrechnung pro gesendeter Audiospur.", "Senden")) return;
            try { key = OpenAiKey.Require(); }
            catch (Exception ex) { Ui.Error("OpenAI", ex); return; }
        }
        var settings = AppSettings.Current;
        var model = WhisperModels.ResolveInstalled(settings.WhisperEditorModel ?? settings.WhisperModel,
            WhisperModels.All, useFallback: settings.WhisperEditorModel == null);
        if (!cloud && model == null)
        {
            if (await Ui.ConfirmAsync("Whisper-Modell fehlt", "Installiere das gewählte lokale Modell unter Einstellungen.", "Einstellungen öffnen"))
                App.MainWindow?.Navigate("settings");
            return;
        }
        var sources = candidates.Where(t => selected != null ? t.Id == selected.Id : t.PodcastKey != "sounds")
            .SelectMany(t => t.Clips.Where(c => !c.MuteAudio))
            .GroupBy(c => c.MediaId).Select(c => c.First())
            .Select(c => (Media: _project.FindMedia(c.MediaId), c.UseIsolation))
            .Where(s => s.Media?.HasAudio == true && File.Exists(s.Media.Path)).ToArray();
        if (sources.Length == 0) { await Ui.InfoAsync("Transkript", "Für diese Auswahl gibt es keine lesbare Audiodatei."); return; }
        if (_podcast == null) return;
        var job = new TranscriptionJob
        {
            ProjectId = _podcast.Id, ProjectName = _podcast.Name, Cloud = cloud, CloudModel = cloudModel,
            ModelPath = model?.LocalPath ?? "", ModelName = model?.ListName ?? "", Language = settings.WhisperLanguage,
            Threads = Math.Clamp(settings.WhisperThreads, 1, 6), Verbatim = settings.WhisperVerbatim, UseVad = settings.WhisperVad,
        };
        foreach (var (source, useIsolation) in sources)
        {
            var media = source!;
            job.Items.Add(new TranscriptionJobItem
            {
                MediaId = media.Id, Duration = media.Duration,
                Name = media.Speaker ?? _project.Tracks.FirstOrDefault(t => t.Clips.Any(c => c.MediaId == media.Id))?.Name ?? media.Name,
                Input = useIsolation && media.IsolatedPath is { } isolated && File.Exists(isolated) ? isolated : media.Path,
            });
        }
        TranscriptionJobs.Enqueue(job);
        if (!FlushManagedProject()) return;
        StatusText.Text = "Transkription läuft im Hintergrund – du kannst normal weiterschneiden.";
    }

    /// <summary>Zeigt der Editor gerade dieses Projekt?</summary>
    internal bool Shows(PodcastProject project) => ReferenceEquals(_podcast, project);

    /// <summary>Ein Hintergrund-Transkript wurde ins offene Projekt geschrieben.</summary>
    internal void TranscriptArrived()
    {
        if (_podcast != null) _podcast.Timeline = _project;
        FlushManagedProject();
        RefreshTranscriptPane();
    }

    private async Task ViewTranscriptAsync(Track? selected)
    {
        var lines = PodcastMedia.SpeakerLines(_project).Where(l => selected == null || l.TrackId == selected.Id).ToArray();
        if (lines.Length == 0) { await Ui.InfoAsync("Podcast-Transkript", "Für diese Auswahl wurde noch kein Text erkannt."); return; }
        var list = new ListView { ItemsSource = lines.Select(x => x.Display).ToArray(), SelectionMode = ListViewSelectionMode.Single,
            MinHeight = 260, MaxHeight = 390, MinWidth = 390 };
        var dialog = new ContentDialog { Title = selected?.Name ?? "Podcast-Transkript", Content = list,
            PrimaryButtonText = "Text / Untertitel speichern …", SecondaryButtonText = "Zur Auswahl springen", CloseButtonText = "Schließen" };
        var result = await Ui.ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Secondary && list.SelectedIndex >= 0)
        {
            Timeline.Playhead = lines[list.SelectedIndex].Start;
            Timeline.EnsurePlayheadVisible();
            UpdateTime();
            RequestFrame();
        }
        if (result != ContentDialogResult.Primary) return;
        try
        {
            var file = await Ui.PickSaveFileAsync(FileSafeName(_podcast?.Name ?? "Podcast"), ("Text mit Namen", ".txt"),
                ("Untertitel SRT", ".srt"), ("Untertitel WebVTT", ".vtt"));
            if (file == null) return;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            string text = ext switch
            {
                ".srt" => string.Join("\n\n", lines.Select((l, i) => $"{i + 1}\n{TimeFormat.Srt(l.Start)} --> {TimeFormat.Srt(l.End)}\n{l.Speaker}: {l.Text}")) + "\n",
                ".vtt" => "WEBVTT\n\n" + string.Join("\n\n", lines.Select(l => $"{TimeFormat.Vtt(l.Start)} --> {TimeFormat.Vtt(l.End)}\n{l.Speaker}: {l.Text}")) + "\n",
                _ => string.Join(Environment.NewLine, lines.Select(l => l.Display)),
            };
            await File.WriteAllTextAsync(file, text);
            Ui.Success("Transkript gespeichert", Path.GetFileName(file));
        }
        catch (Exception ex) { Ui.Error("Transkript speichern", ex); }
    }

    private async void SeparateSpeakers_Click(object sender, RoutedEventArgs e)
    {
        if (_podcast == null || Busy) return;
        var clip = Timeline.SelectedClip;
        var parent = Timeline.SelectedTrack;
        var media = clip != null ? _project.FindMedia(clip.MediaId) : null;
        if (clip == null || parent == null || media?.HasAudio != true || parent.Kind == TrackKind.Text)
        {
            await Ui.InfoAsync("Sprecher aufteilen", "Wähle einen Clip mit mehreren Stimmen in der Timeline aus.");
            return;
        }
        if (!PodcastSpeakers.ModelsInstalled)
        {
            if (await Ui.ConfirmAsync("Lokale Sprechermodelle fehlen", "Lade die Modelle einmalig unter Einstellungen.", "Einstellungen öffnen"))
                App.MainWindow?.Navigate("settings");
            return;
        }
        var count = new ComboBox { Header = "Personen in diesem Clip", ItemsSource = Enumerable.Range(2, 5).ToArray(),
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var dialog = new ContentDialog
        {
            Title = "Sprecher aufteilen",
            Content = new StackPanel
            {
                Spacing = 10, Children =
                {
                    new TextBlock { Text = "Das Studio ordnet Sprechabschnitte Personen zu. Spricht jemand gleichzeitig, kann die andere Stimme im Ausschnitt hörbar bleiben.",
                        TextWrapping = TextWrapping.Wrap },
                    count,
                },
            },
            PrimaryButtonText = "Stimmen erkennen", CloseButtonText = "Abbrechen",
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        IReadOnlyList<SpeakerInterval> segments = Array.Empty<SpeakerInterval>();
        var source = clip.UseIsolation && media.IsolatedPath is { } isolated && File.Exists(isolated) ? isolated : media.Path;
        await RunBusyAsync("Erkenne Sprecherabschnitte", async (progress, ct) =>
        {
            segments = await PodcastSpeakers.DetectAsync(source, clip.In, clip.Duration * clip.Speed,
                (int)count.SelectedItem, progress, ct);
        });
        if (segments.Count == 0) return;
        var names = segments.Select(x => x.Speaker).Distinct().Order().ToDictionary(id => id,
            id => new TextBox { Header = $"Sprecher {id + 1}", Text = $"Sprecher {id + 1}", MaxLength = 70 });
        var panel = new StackPanel { Spacing = 8 };
        foreach (var field in names.Values) panel.Children.Add(field);
        if (await Ui.ShowDialogAsync(new ContentDialog { Title = "Sprecher benennen", Content = panel,
            PrimaryButtonText = "Als Spuren übernehmen", CloseButtonText = "Abbrechen" }) != ContentDialogResult.Primary) return;
        PushUndo();
        clip.MuteAudio = true;
        foreach (var (id, field) in names)
        {
            var name = string.IsNullOrWhiteSpace(field.Text) ? $"Sprecher {id + 1}" : field.Text.Trim();
            var track = _podcast.TrackFor($"speaker:{Guid.NewGuid():N}", name, TrackKind.Audio);
            track.Volume = parent.Volume;
            foreach (var section in segments.Where(x => x.Speaker == id))
            {
                var part = clip.CloneWithNewId();
                part.In += section.Start;
                part.Start += section.Start / clip.Speed;
                part.Duration = (section.End - section.Start) / clip.Speed;
                part.Name = part.SpeakerOverride = name;
                part.MuteAudio = false;
                part.AudioFadeIn = part.AudioFadeOut = Math.Min(0.022, part.Duration / 3);
                track.Clips.Add(part);
            }
        }
        Timeline.Rebuild();
        MarkDirty();
        RequestFrame();
        Ui.Success("Sprecher aufgeteilt", $"{names.Count} Spuren wurden aus den erkannten Sprechabschnitten erstellt.");
    }

    private static string FileSafeName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        name = name.Trim(' ', '.');
        return name.Length == 0 ? "Podcast" : name[..Math.Min(name.Length, 90)];
    }
}
