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
        if (to - from is < 0.075 or > 45)
        {
            await Ui.InfoAsync("Neu einsprechen", "Wähle einen Bereich von 75 Millisekunden bis 45 Sekunden innerhalb eines Clips.");
            return;
        }

        StopPlayback();
        CapturedMedia? raw = null;
        string? fit = null;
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
            var text = new TextBox { Header = "Neuer Wortlaut", MaxLength = 400, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true };
            var enhance = new CheckBox { Content = "Stimme leicht angleichen und Rauschen reduzieren" };
            var details = new TextBlock { Text = $"{speaker} · {to - from:0.00} s. Sprich nur den neuen Wortlaut.", TextWrapping = TextWrapping.Wrap };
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
            take.Start(store, project.Id, new[] { new MicrophoneSlot { DeviceId = mic.Id, Name = speaker } },
                Array.Empty<StudioDevice?>(), false);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
            var meter = new ProgressBar { Maximum = 1 };
            var elapsed = new TextBlock { Text = "00:00.000" };
            var end = new ContentDialog
            {
                Title = "Korrektur wird aufgenommen", PrimaryButtonText = "Aufnahme beenden", CloseButtonText = "Verwerfen",
                Content = new StackPanel { Spacing = 10, Children = { new TextBlock { Text = speaker }, elapsed, meter } },
            };
            timer.Tick += (_, _) =>
            {
                meter.Value = take.Peak(0);
                elapsed.Text = TimeFormat.Format(take.Elapsed);
                if (take.Elapsed >= 50) end.Hide();
            };
            ContentDialogResult result;
            _recordingCorrection = true;
            timer.Start();
            try { result = await Ui.ShowDialogAsync(end); }
            finally
            {
                timer.Stop();
                try { raw = (await take.StopAsync()).FirstOrDefault(); }
                finally { _recordingCorrection = false; }
            }
            if (result != ContentDialogResult.Primary || raw == null) return;
            fit = store.NewMedia(project.Id, ".wav");
            var original = _project.FindClip(clipId)?.Clip;
            var media = original != null ? _project.FindMedia(original.MediaId) : null;
            var reference = original?.UseIsolation == true ? media?.IsolatedPath ?? media?.Path : media?.Path;
            double referenceStart = original == null ? 0 : original.In + (from - original.Start) * original.Speed;
            bool prepared = false;
            await RunBusyAsync("Neuaufnahme wird vorbereitet", async (progress, ct) =>
            {
                await PodcastReplacement.PrepareAsync(raw.Path, fit, to - from, ct, enhance.IsChecked == true,
                    reference, referenceStart, (to - from) * (original?.Speed ?? 1));
                prepared = true;
                progress.Report(1);
            });
            if (!prepared) return;

            using var player = new SoundPlayback();
            var play = new Button { Content = "Neue Aufnahme vorhören" };
            play.Click += (_, _) => { try { player.Play(fit); } catch (Exception ex) { Ui.Error("Vorhören", ex); } };
            var review = new ContentDialog
            {
                Title = "Aufnahme einsetzen?",
                Content = new StackPanel { Spacing = 10, Children = {
                    new TextBlock { Text = text.Text.Trim(), TextWrapping = TextWrapping.Wrap }, play,
                    new TextBlock { Text = "Die neue Stimme wird auf die markierte Länge angepasst. Bild und übrige Spuren bleiben synchron.", TextWrapping = TextWrapping.Wrap },
                } },
                PrimaryButtonText = "Einsetzen", CloseButtonText = "Abbrechen",
            };
            if (await Ui.ShowDialogAsync(review) != ContentDialogResult.Primary) return;
            PushUndo();
            var replacement = PodcastReplacement.Apply(project, clipId, from, to, fit, text.Text.Trim(), speaker);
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
            if (raw != null) TryDeleteCorrection(raw.Path);
            if (!keepFit && fit != null) TryDeleteCorrection(fit);
        }
    }

    private static void TryDeleteCorrection(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
    }
}
