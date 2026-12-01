using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

public sealed partial class StudioPage
{
    private LivePodcastSpeech? _liveSpeech;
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
            ItemsSource = new[] { "Live-Transkript aus", "Lokal · Tiny / Base", "OpenAI · kurze Audioabschnitte" },
            SelectedIndex = project.LiveTranscriptMode switch { "local" => 1, "cloud" => 2, _ => 0 },
        };
        var final = new CheckBox { Content = "Nach der Aufnahme lokal genau transkribieren", IsChecked = project.FinalLocalTranscript };
        var auto = new CheckBox { Content = "OpenAI-Zwischenstand etwa alle 3 Minuten", IsChecked = project.AutoLiveSummary };
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex > 0) final.IsChecked = true; };
        var dialog = new ContentDialog
        {
            Title = "Transkription & OpenAI",
            Content = new StackPanel
            {
                Spacing = 8, Children =
                {
                    new TextBlock { Text = "Lokal bleibt auf diesem PC. OpenAI-Live sendet 8-Sekunden-Audioabschnitte pro Mikrofon. Für Zusammenfassungen wird Text gesendet. API-Nutzung wird separat abgerechnet.", TextWrapping = TextWrapping.Wrap },
                    mode, final, cloud, auto,
                },
            },
            PrimaryButtonText = "Speichern", CloseButtonText = "Abbrechen",
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (cloud.IsChecked != true && mode.SelectedIndex == 2)
        {
            await Ui.InfoAsync("OpenAI ist deaktiviert", "Erlaube OpenAI für dieses Projekt oder wähle die lokale Erkennung.");
            return;
        }
        project.CloudEnabled = cloud.IsChecked == true;
        project.LiveTranscriptMode = mode.SelectedIndex == 2 ? "cloud" : mode.SelectedIndex == 1 ? "local" : "off";
        project.FinalLocalTranscript = final.IsChecked == true;
        project.AutoLiveSummary = project.CloudEnabled && auto.IsChecked == true && mode.SelectedIndex > 0;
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
            "cloud" => "OpenAI für die nächste Aufnahme aktiviert",
            _ => "Gespeicherter Zwischenstand",
        };
        LiveText.Text = project?.LastLiveTranscript ?? "";
        LiveSummaryButton.IsEnabled = project?.CloudEnabled == true && OpenAiKey.Exists && project.LastLiveTranscript != null;
        PodcastMarkdown.Render(LiveSummaryText, project?.SummaryMarkdown ?? "");
    }

    private void BeginLiveSpeech(PodcastProject project)
    {
        _liveLines.Clear();
        _speechError = false;
        _nextSummaryAt = 180;
        ShowSavedLiveSpeech();
        if (project.LiveTranscriptMode == "off") return;
        LivePanel.IsExpanded = true;
        LiveText.Text = "";
        LiveSummaryButton.IsEnabled = false;
        string? key = null;
        TranscriptionOptions? local = null;
        if (project.LiveTranscriptMode == "cloud")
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
        LiveState.Text = key != null ? "OpenAI-Live · Ergebnisse in kurzen Abschnitten" : "Lokales Live-Transkript · Ergebnisse in kurzen Abschnitten";
        _liveSpeech = new LivePodcastSpeech(key, local, AppSettings.Current.WhisperLanguage,
            new Progress<LiveSpeechLine>(line =>
            {
                if (Project != project || (!_stopping && !Recording)) return;
                _liveLines.Add(line with { At = line.At + _takeBase });
                LiveText.Text = string.Join(Environment.NewLine, _liveLines.OrderBy(l => l.At).TakeLast(16).Select(DisplayLiveLine));
                LiveSummaryButton.IsEnabled = project.CloudEnabled && OpenAiKey.Exists && _summaryRequest == null;
            }), new Progress<string>(message =>
            {
                _speechError = true;
                LiveState.Text = "Live-Transkript unterbrochen · " + message;
            }));
    }

    private static string DisplayLiveLine(LiveSpeechLine line) => $"[{TimeFormat.Format(line.At, false)}] {line.Speaker}: {line.Text}";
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
        var settings = AppSettings.Current;
        var model = WhisperModels.Installed.FirstOrDefault(m => m.FileName == settings.WhisperModel)
            ?? WhisperModels.Installed.FirstOrDefault();
        if (model == null)
        {
            App.MainWindow?.ShowError("Lokales Transkript", "Installiere ein Whisper-Modell in den Einstellungen. Der Take ist gespeichert.");
            return;
        }
        var options = new TranscriptionOptions
        {
            ModelPath = model.LocalPath, Language = settings.WhisperLanguage, Threads = Math.Clamp(settings.WhisperThreads, 1, 4),
            Verbatim = settings.WhisperVerbatim,
        };
        using var cts = _finalSpeech = new CancellationTokenSource();
        CancelWork.Visibility = Visibility.Visible;
        try
        {
            foreach (var mic in mics)
            {
                var media = mic.Media;
                string prefix = $"Lokales Transkript · {media.Speaker}";
                var progress = new Progress<double>(value => StatusText.Text = $"{prefix} · {value:P0}");
                StatusText.Text = prefix;
                media.PodcastTranscript = await Task.Run(() => PodcastMedia.TranscribeAsync(media.IsolatedPath ?? media.Path,
                    media.Duration, options, progress, cts.Token), cts.Token);
                Store.Save(project);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) { App.MainWindow?.ShowError("Lokales Transkript", ex.Message); }
        finally { _finalSpeech = null; CancelWork.Visibility = Visibility.Collapsed; }
    }
}
