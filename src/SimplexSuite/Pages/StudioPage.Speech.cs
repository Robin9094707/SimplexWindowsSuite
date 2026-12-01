using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

public sealed partial class StudioPage
{
    private ILivePodcastSpeech? _liveSpeech;
    private readonly Dictionary<string, LiveSpeechLine> _liveDrafts = new();
    private readonly List<LiveSpeechLine> _liveLines = new();
    private CancellationTokenSource? _finalSpeech;
    private CancellationTokenSource? _summaryRequest;
    private double _nextSummaryAt;
    private bool _speechError;

    private async void SpeechSettings_Click(object sender, RoutedEventArgs e)
    {
        if (Project is not { } project || Recording || Busy) return;
        var cloud = new CheckBox { Content = "OpenAI für diese Folge erlauben", IsChecked = project.CloudEnabled };
        var mode = new ComboBox
        {
            Header = "Während der Aufnahme",
            ItemsSource = new[] { "Live-Transkript aus", "Lokal · nach Sprechpausen", "OpenAI · nach Sprechpausen", "OpenAI · direkt beim Sprechen" },
            SelectedIndex = project.LiveTranscriptMode switch { "local" => 1, "cloud" => 2, "realtime" => 3, _ => 0 },
        };
        var final = new ComboBox
        {
            Header = "Finales Transkript nach Aufnahme",
            ItemsSource = new[] { "Manuell starten", "Lokal · genaue Wortzeiten", "OpenAI · ohne lokales Modell" },
            SelectedIndex = project.EffectiveFinalProvider switch { "local" => 1, "cloud" => 2, _ => 0 },
        };
        var models = new ComboBox { Header = "OpenAI · nach Sprechpausen / final", ItemsSource = PodcastOpenAi.FileModels,
            SelectedItem = PodcastOpenAi.FileModel(project.CloudTranscriptionModel) };
        var streaming = new ComboBox { Header = "OpenAI · Wortstrom", ItemsSource = PodcastOpenAi.StreamingModels,
            SelectedItem = PodcastOpenAi.StreamingModel(project.CloudStreamingModel) };
        var auto = new CheckBox { Content = "OpenAI-Zwischenstand etwa alle 3 Minuten", IsChecked = project.AutoLiveSummary };
        var controls = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = "Preise gelten pro gesendeter Audiominute je Mikrofon. Ohne OpenAI-Freigabe bleibt Audio komplett lokal.", TextWrapping = TextWrapping.Wrap },
            cloud, mode, final, models, streaming, auto,
            new TextBlock { Text = "Mikrofone für die Transkription", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
        }};
        var microphones = _settings.ActiveHost.Mics.Select((mic, i) => new CheckBox
        {
            Content = $"{i + 1} · {mic.Name}", IsChecked = !project.ExcludedTranscriptSlots.Contains(i),
        }).ToArray();
        foreach (var mic in microphones) controls.Children.Add(mic);
        var dialog = new ContentDialog
        {
            Title = "Transkription & OpenAI",
            Content = new ScrollViewer { Content = controls, MaxHeight = 510 },
            PrimaryButtonText = "Speichern", CloseButtonText = "Abbrechen",
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        bool cloudEnabled = cloud.IsChecked == true;
        if (!cloudEnabled && (mode.SelectedIndex >= 2 || final.SelectedIndex == 2))
        {
            await Ui.InfoAsync("OpenAI ist deaktiviert", "Erlaube OpenAI für dieses Projekt oder wähle für Vorschau und Endfassung einen lokalen Modus.");
            return;
        }
        project.CloudEnabled = cloudEnabled;
        project.LiveTranscriptMode = mode.SelectedIndex switch { 1 => "local", 2 => "cloud", 3 => "realtime", _ => "off" };
        project.FinalTranscriptProvider = final.SelectedIndex switch { 1 => "local", 2 => "cloud", _ => "off" };
        project.FinalLocalTranscript = final.SelectedIndex == 1;
        project.CloudTranscriptionModel = ((CloudSpeechModel)models.SelectedItem).Id;
        project.CloudStreamingModel = ((CloudSpeechModel)streaming.SelectedItem).Id;
        project.AutoLiveSummary = project.CloudEnabled && auto.IsChecked == true && mode.SelectedIndex > 0;
        project.ExcludedTranscriptSlots = Enumerable.Range(0, microphones.Length)
            .Where(i => microphones[i].IsChecked != true).ToList();
        try { Store.Save(project); ShowSavedLiveSpeech(); }
        catch (Exception ex) { Ui.Error("Transkriptionsoptionen speichern", ex); }
    }

    private void ShowSavedLiveSpeech()
    {
        var project = Project;
        LivePanel.Visibility = project != null && (project.LastLiveTranscript != null || project.SummaryMarkdown != null || project.LiveTranscriptMode != "off")
            ? Visibility.Visible : Visibility.Collapsed;
        LiveState.Text = project?.LiveTranscriptMode switch
        {
            "local" => "Lokal bereit · Tiny oder Base",
            "cloud" or "realtime" => "OpenAI für die nächste Aufnahme aktiviert",
            _ => "Gespeicherter Zwischenstand",
        };
        LiveText.Text = project?.LastLiveTranscript ?? "";
        LiveSummaryButton.IsEnabled = project?.CloudEnabled == true && OpenAiKey.Exists && project.LastLiveTranscript != null;
        PodcastMarkdown.Render(LiveSummaryText, project?.SummaryMarkdown ?? "");
    }

    private void BeginLiveSpeech(PodcastProject project)
    {
        _liveLines.Clear();
        _liveDrafts.Clear();
        _speechError = false;
        _nextSummaryAt = 180;
        ShowSavedLiveSpeech();
        if (project.LiveTranscriptMode == "off") return;
        LivePanel.IsExpanded = true;
        LiveText.Text = "";
        LiveSummaryButton.IsEnabled = false;
        string? key = null;
        TranscriptionOptions? local = null;
        if (project.LiveTranscriptMode is "cloud" or "realtime")
        {
            if (!project.CloudEnabled || !OpenAiKey.Exists)
            {
                LiveState.Text = "OpenAI-Live wartet auf einen API-Schlüssel und die Projektfreigabe. Die Aufnahme läuft lokal.";
                return;
            }
            try { key = OpenAiKey.Require(); }
            catch (Exception ex) { LiveState.Text = ex.Message; return; }
        }
        else
        {
            var model = WhisperModels.Installed.FirstOrDefault(m => m.FileName is "ggml-tiny.bin" or "ggml-base.bin");
            if (model == null)
            {
                LiveState.Text = "Installiere Tiny oder Base für das lokale Live-Transkript. Audio wird weiterhin aufgenommen.";
                return;
            }
            local = new TranscriptionOptions { ModelPath = model.LocalPath, Language = AppSettings.Current.WhisperLanguage, Threads = 2, Verbatim = false };
        }
        bool realtime = project.LiveTranscriptMode == "realtime";
        LiveState.Text = realtime ? "OpenAI-Wortstrom · Entwurf wird beim Sprechen aktualisiert"
            : key != null ? "OpenAI · nach kurzen Sprechpausen" : "Lokal · nach kurzen Sprechpausen";
        var lines = new Progress<LiveSpeechLine>(line =>
        {
            if (Project != project || (!_stopping && !Recording)) return;
            line = line with { At = line.At + _takeBase };
            if (line.PendingId is { } id)
            {
                if (line.IsPending) _liveDrafts[id] = line;
                else _liveDrafts.Remove(id);
            }
            if (!line.IsPending && !string.IsNullOrWhiteSpace(line.Text)) _liveLines.Add(line);
            LiveText.Text = string.Join(Environment.NewLine, _liveLines.Concat(_liveDrafts.Values).OrderBy(l => l.At).TakeLast(16).Select(DisplayLiveLine));
            LiveSummaryButton.IsEnabled = project.CloudEnabled && OpenAiKey.Exists && _summaryRequest == null && _liveLines.Count > 0;
        });
        var failures = new Progress<string>(message =>
        {
            _speechError = true;
            LiveState.Text = "Live-Transkript unterbrochen · " + message;
        });
        var language = AppSettings.Current.WhisperLanguage;
        _liveSpeech = realtime
            ? new RealtimePodcastSpeech(key!, PodcastOpenAi.StreamingModel(project.CloudStreamingModel).Id, language, lines, failures)
            : new LivePodcastSpeech(key, local, language, lines, failures,
                key != null ? PodcastOpenAi.FileModel(project.CloudTranscriptionModel).Id : PodcastOpenAi.TranscriptionModel);
    }

    private static string DisplayLiveLine(LiveSpeechLine line) => $"[{TimeFormat.Format(line.At, false)}] {line.Speaker}{(line.IsPending ? " (Entwurf)" : "")}: {line.Text}";
    private string LiveTranscriptText() => string.Join(Environment.NewLine, _liveLines.OrderBy(l => l.At).Select(DisplayLiveLine));

    private void TickLiveSpeech(double elapsed)
    {
        if (_liveSpeech is { Dropped: > 0 } speech && !_speechError)
            LiveState.Text = $"Live-Erkennung im Rückstand · {speech.Dropped} Abschnitte übersprungen";
        if (Project?.AutoLiveSummary != true || elapsed < _nextSummaryAt || _summaryRequest != null || _liveLines.Count == 0) return;
        _nextSummaryAt = elapsed + 180;
        _ = UpdateLiveSummaryAsync();
    }

    private async void LiveSummary_Click(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync("Zwischenstand an OpenAI senden?", "Dafür werden Sprecherbezeichnungen, Zeitmarken und der erkannte Text gesendet.", "Zusammenfassen")) return;
        await UpdateLiveSummaryAsync();
    }

    private async Task UpdateLiveSummaryAsync()
    {
        if (Project is not { CloudEnabled: true } project || _summaryRequest != null) return;
        var lines = _liveLines.Count > 0 && Recording ? LiveTranscriptText() : project.LastLiveTranscript;
        if (string.IsNullOrWhiteSpace(lines)) return;
        using var cts = _summaryRequest = new CancellationTokenSource();
        LiveSummaryButton.IsEnabled = false;
        try
        {
            var summary = await PodcastOpenAi.SummarizeAsync(OpenAiKey.Require(), lines.Split('\n'), cts.Token);
            if (Project != project || cts.IsCancellationRequested) return;
            project.SummaryMarkdown = summary;
            Store.Save(project);
            PodcastMarkdown.Render(LiveSummaryText, summary);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) { LiveState.Text = "Zwischenstand fehlgeschlagen · " + ex.Message; }
        finally
        {
            _summaryRequest = null;
            LiveSummaryButton.IsEnabled = Project == project && project.CloudEnabled && OpenAiKey.Exists
                && (_liveLines.Count > 0 || project.LastLiveTranscript != null);
        }
    }

    private async Task StopLiveSpeechAsync(bool complete)
    {
        _summaryRequest?.Cancel();
        var live = _liveSpeech;
        _liveSpeech = null;
        if (live == null) return;
        try { if (complete) await live.CompleteAsync(); }
        finally { await live.DisposeAsync(); }
    }

    private async Task TranscribeFinalTakeAsync(PodcastProject project, IReadOnlyList<IsolationInput> mics)
    {
        bool cloud = project.EffectiveFinalProvider == "cloud";
        if (cloud && (!project.CloudEnabled || !OpenAiKey.Exists))
        {
            App.MainWindow?.ShowError("OpenAI-Transkript", "Für die Endfassung fehlt der API-Schlüssel oder die Freigabe. Die Aufnahme ist gespeichert.");
            return;
        }
        var settings = AppSettings.Current;
        var model = WhisperModels.Installed.FirstOrDefault(m => m.FileName == settings.WhisperModel)
            ?? WhisperModels.Installed.FirstOrDefault();
        if (model == null && !cloud)
        {
            App.MainWindow?.ShowError("Lokales Transkript", "Installiere ein Whisper-Modell in den Einstellungen. Der Take ist gespeichert.");
            return;
        }
        var options = new TranscriptionOptions
        {
            ModelPath = model?.LocalPath ?? "", Language = settings.WhisperLanguage, Threads = Math.Clamp(settings.WhisperThreads, 1, 4),
            Verbatim = settings.WhisperVerbatim,
        };
        using var cts = _finalSpeech = new CancellationTokenSource();
        CancelWork.Visibility = Visibility.Visible;
        try
        {
            string? key = cloud ? OpenAiKey.Require() : null;
            var cloudModel = PodcastOpenAi.FileModel(project.CloudTranscriptionModel).Id;
            foreach (var mic in mics)
            {
                var media = mic.Media;
                string prefix = $"{(cloud ? "OpenAI" : "Lokal")} · {media.Speaker}";
                var progress = new Progress<double>(value => StatusText.Text = $"{prefix} · {value:P0}");
                StatusText.Text = prefix;
                var input = media.IsolatedPath ?? media.Path;
                media.PodcastTranscript = cloud
                    ? await PodcastOpenAi.TranscribeRecordingAsync(key!, cloudModel, input, media.Duration, options.Language, progress, cts.Token)
                    : await Task.Run(() => PodcastMedia.TranscribeAsync(input, media.Duration, options, progress, cts.Token), cts.Token);
                media.TranscriptUsesSegments = cloud && cloudModel != "whisper-1";
                Store.Save(project);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) { App.MainWindow?.ShowError("Transkript", ex.Message); }
        finally { _finalSpeech = null; CancelWork.Visibility = Visibility.Collapsed; }
    }
}
