using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

public sealed partial class VideoPage
{
    private string? _listenSpeaker;
    private bool _recordingCorrection;

    private MenuFlyout CreateClipMenu(Track track, Clip clip)
    {
        var menu = new MenuFlyout();
        Add("Clip-Eigenschaften", () => { Timeline.Select(clip.Id); SetOverview(false); return Task.CompletedTask; });
        Add("Podcast-Übersicht", () => { SetOverview(true); SeekTo(clip.Start); return Task.CompletedTask; });
        Add("Clip vergrößern", () => { Timeline.Select(clip.Id); Timeline.FocusSelection(); return Task.CompletedTask; });
        Add("Clip einzeln anhören", () => ListenAsync(clip.Start, clip.End, track.Id, clip.Id));
        if (!track.Locked && _project.FindMedia(clip.MediaId)?.HasAudio == true)
            Add("Neu einsprechen …", () =>
            {
                var range = Timeline.Range;
                return ReplaceSpeechAsync(clip.Id, Math.Max(clip.Start, range?.Start ?? clip.Start),
                    Math.Min(clip.End, range?.End ?? clip.End), clip.SpeakerOverride ??
                    _project.FindMedia(clip.MediaId)?.Speaker ?? track.Name);
            });
        Add("Markierten Bereich schneiden …", async () =>
        {
            if (Timeline.Range is { } range) await ConfirmCutAsync(range.Start, range.End, "Markierten Zeitraum entfernen?");
            else await Ui.InfoAsync("Bereich schneiden", "Halte Umschalt gedrückt und ziehe über den zu entfernenden Abschnitt.");
        });
        Add("Clip löschen …", async () =>
        {
            Timeline.ClearRange();
            Timeline.Select(clip.Id);
            await DeleteSelectedAsync(false);
        });
        return menu;

        void Add(string name, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += async (_, _) => { if (!Busy) await action(); };
            menu.Items.Add(item);
        }
    }

    private async void ListenLine_Click(object sender, RoutedEventArgs e)
    {
        if (_shownLine is { } line) await ListenAsync(line.Start, line.End, line.TrackId, line.ClipId);
    }

    private async void ListenSpeaker_Click(object sender, RoutedEventArgs e)
    {
        if (_shownLine is not { } line) return;
        var speaker = _overviewLines.Where(l => l.Speaker == line.Speaker).ToArray();
        if (speaker.Length > 0) await ListenAsync(speaker[0].Start, speaker.Max(l => l.End), null, null, line.Speaker);
    }

    private async Task ListenAsync(double from, double end, Guid? track, Guid? clip, string? speaker = null)
    {
        if (Busy || end <= from) return;
        StopPlayback();
        Timeline.Playhead = from;
        Timeline.EnsurePlayheadVisible();
        _listen = (end, track, clip);
        _listenSpeaker = speaker;
        await PlayPreviewAsync(from);
    }

    private async void ReplaceSpeech_Click(object sender, RoutedEventArgs e)
    {
        if (_wordSpan is { } span && _selectedWordsLine is { } line)
            await ReplaceSpeechAsync(line.ClipId, span.Start, span.End, line.Speaker);
    }

    private async Task ReplaceSpeechAsync(Guid clipId, double from, double to, string speaker)
    {
        if (Busy || _podcast is not { } project || _store is not { } store) return;
        if (to - from is < PodcastReplacement.MinimumSeconds or > 45)
        {
            await Ui.InfoAsync("Neu einsprechen", "Wähle einen Bereich von 50 Millisekunden bis 45 Sekunden innerhalb eines Clips.");
            return;
        }

        StopPlayback();
        CapturedMedia? raw = null;
        string? fit = null;
        string? context = null;
        bool keepFit = false;
        try
        {
            var devices = PodcastCapture.Microphones();
            if (devices.Count == 0) throw new InvalidOperationException("Windows hat kein Aufnahmegerät gefunden.");
            var device = new ComboBox { Header = "Mikrofon", ItemsSource = devices, SelectedIndex = 0 };
            var originalTrack = _project.FindClip(clipId)?.Track;
            var savedDevice = originalTrack?.PodcastKey is { } key && key.StartsWith("mic:", StringComparison.Ordinal)
                ? devices.FirstOrDefault(d => d.Id == key[4..]) : null;
            if (savedDevice != null) device.SelectedItem = savedDevice;
            var text = new TextBox { Header = "Neuer Wortlaut", MaxLength = 400, TextWrapping = TextWrapping.Wrap };
            var model = RetakeModels.Selected;
            var enhance = new CheckBox { IsChecked = true, Content = model.IsInstalled ? model.Name + " und Pegelabgleich"
                : "Pegelabgleich (RNNoise-Modell fehlt)" };
            double seconds = to - from;
            var details = new TextBlock { Text = $"{speaker} · {seconds:0.000} s. Nach dem Countdown beginnt die Aufnahme und stoppt automatisch.",
                TextWrapping = TextWrapping.Wrap };
            var dialog = new ContentDialog
            {
                Title = "Wort oder Satz neu einsprechen",
                PrimaryButtonText = "Aufnahme starten", CloseButtonText = "Abbrechen",
                Content = new StackPanel { Spacing = 8, Children = { details, device, text, enhance } },
            };
            if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
            if (string.IsNullOrWhiteSpace(text.Text)) throw new ArgumentException("Gib den neuen Wortlaut für das Transkript ein.");
            var mic = (StudioDevice)device.SelectedItem;
            var take = new PodcastCapture();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            var meter = new ProgressBar { Maximum = 1 };
            var elapsed = new TextBlock { Text = "3", FontSize = 32, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            var end = new ContentDialog
            {
                Title = "Neuaufnahme", CloseButtonText = "Abbrechen",
                Content = new StackPanel { Spacing = 10, Children = {
                    new TextBlock { Text = text.Text.Trim(), TextWrapping = TextWrapping.Wrap }, elapsed, meter } },
            };
            var countdown = new System.Diagnostics.Stopwatch();
            bool started = false, complete = false;
            Exception? captureError = null;
            end.Opened += (_, _) => { countdown.Start(); timer.Start(); };
            timer.Tick += (_, _) =>
            {
                if (!started)
                {
                    if (countdown.Elapsed.TotalSeconds < 3)
                    {
                        elapsed.Text = Math.Ceiling(3 - countdown.Elapsed.TotalSeconds).ToString("0");
                        return;
                    }
                    elapsed.Text = "Jetzt sprechen";
                    elapsed.Foreground = Ui.ThemeBrush("SystemFillColorCriticalBrush");
                    try
                    {
                        take.Start(store, project.Id, new[] { new MicrophoneSlot { DeviceId = mic.Id, Name = speaker } },
                            Array.Empty<StudioDevice?>(), false, durationLimit: seconds);
                        started = true;
                    }
                    catch (Exception ex) { captureError = ex; end.Hide(); }
                    return;
                }
                meter.Value = Math.Clamp(take.Elapsed / seconds, 0, 1);
                if (take.LimitReached) { complete = true; end.Hide(); }
                else if (take.Missing(0) || take.Elapsed > seconds + 1.5)
                {
                    captureError = new IOException("Das Mikrofon hat die markierte Zeit nicht vollständig aufgenommen.");
                    end.Hide();
                }
            };
            _recordingCorrection = true;
            try { await Ui.ShowDialogAsync(end); }
            finally
            {
                timer.Stop();
                try { if (started) raw = (await take.StopAsync()).FirstOrDefault(); }
                finally { _recordingCorrection = false; }
            }
            if (captureError != null) throw captureError;
            if (!complete || raw == null) return;
            fit = store.NewMedia(project.Id, ".wav");
            var original = _project.FindClip(clipId)?.Clip;
            var media = original != null ? _project.FindMedia(original.MediaId) : null;
            var reference = original?.UseIsolation == true && media?.IsolatedPath is { } isolated && File.Exists(isolated)
                ? isolated : media?.Path;
            bool preparedEdges = reference != null && File.Exists(reference);
            string correction = text.Text.Trim();
            double referenceStart = original == null ? 0 : original.In + (from - original.Start) * original.Speed;
            bool prepared = false;
            await RunBusyAsync("Neuaufnahme wird vorbereitet", async (progress, ct) =>
            {
                await PodcastReplacement.PrepareAsync(raw.Path, fit, to - from, ct, enhance.IsChecked == true,
                    reference, referenceStart, seconds * (original?.Speed ?? 1), model.IsInstalled ? model.Path : null);
                var previewProject = new PodcastProject { Timeline = _project.DeepClone() };
                PodcastReplacement.Apply(previewProject, clipId, from, to, fit, correction, speaker, preparedEdges);
                double previewStart = Math.Max(0, from - 1.4);
                context = await RenderGraphBuilder.RenderPreviewAsync(previewProject.Timeline, previewStart,
                    to + 1.4 - previewStart, 1, null, ct, audioOnly: true);
                prepared = true;
                progress.Report(1);
            });
            if (!prepared) return;

            using var player = new SoundPlayback();
            var play = new Button { Content = "Übergang im Satz anhören" };
            play.Click += (_, _) => { try { player.Play(context!); } catch (Exception ex) { Ui.Error("Vorhören", ex); } };
            var review = new ContentDialog
            {
                Title = "Aufnahme einsetzen?",
                Content = new StackPanel { Spacing = 10, Children = {
                    new TextBlock { Text = correction, TextWrapping = TextWrapping.Wrap }, play,
                    new TextBlock { Text = $"Ersatz im markierten Abschnitt · {seconds:0.000} s", TextWrapping = TextWrapping.Wrap },
                } },
                PrimaryButtonText = "Einsetzen", CloseButtonText = "Abbrechen",
            };
            if (await Ui.ShowDialogAsync(review) != ContentDialogResult.Primary) return;
            PushUndo();
            var replacement = PodcastReplacement.Apply(project, clipId, from, to, fit, correction, speaker, preparedEdges);
            keepFit = true;
            Timeline.Rebuild();
            Timeline.Select(replacement.Id);
            Timeline.Playhead = from;
            Timeline.ClearRange();
            MarkDirty();
            RebuildMediaList();
            _ = LoadPreviewsAsync(_project, new[] { _project.FindMedia(replacement.MediaId)! });
            SetOverview(true);
            RequestFrame();
        }
        catch (Exception ex) { Ui.Error("Korrektur neu einsprechen", ex); }
        finally
        {
            DeletePreview(context);
            if (raw != null) TryDeleteCorrection(raw.Path);
            if (!keepFit && fit != null) TryDeleteCorrection(fit);
        }
    }

    private static void TryDeleteCorrection(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
    }
}
