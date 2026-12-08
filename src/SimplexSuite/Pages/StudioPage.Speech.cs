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
    private int _speechGeneration;

    private static ComboBox ProjectModelBox(string header, string? selected, IEnumerable<WhisperModelInfo> models)
    {
        var box = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.Items.Add(new ComboBoxItem { Content = "App-Einstellung verwenden", Tag = "" });
        foreach (var model in models)
            box.Items.Add(new ComboBoxItem { Content = model.ListName + (model.IsInstalled ? "" : " (nicht installiert)"), Tag = model.FileName });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, selected)) ?? box.Items[0];
        return box;
    }

    private static string? ProjectModel(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string is { Length: > 0 } file ? file : null;

    private async void SpeechSettings_Click(object sender, RoutedEventArgs e)
    {
        if (Project is not { } project || Recording || Busy) return;
        var cloud = new CheckBox { Content = "OpenAI für diese Folge erlauben", IsChecked = project.CloudEnabled };
        var mode = new ComboBox
        {
            Header = "Während der Aufnahme",
            ItemsSource = new[] { "Live-Transkript aus", "Lokal · während des Sprechens", "OpenAI · nach Sprechpausen", "OpenAI · direkt beim Sprechen" },
            SelectedIndex = project.LiveTranscriptMode switch { "local" => 1, "cloud" => 2, "realtime" => 3, _ => 0 },
        };
        var final = new ComboBox
        {
            Header = "Finales Transkript nach Aufnahme",
            ItemsSource = new[] { "Manuell starten", "Lokal · genaue Wortzeiten", "OpenAI · ohne lokales Modell" },
            SelectedIndex = project.EffectiveFinalProvider switch { "local" => 1, "cloud" => 2, _ => 0 },
        };
        var localLive = ProjectModelBox("Lokales Live-Modell", project.LiveLocalModel, WhisperModels.All.Where(WhisperModels.SuitableForLive));
        var localFinal = ProjectModelBox("Lokales Modell für die Endfassung", project.FinalLocalModel, WhisperModels.All);
        var autoLocal = new CheckBox { Content = "Lokalen Zwischenstand etwa alle 3 Minuten erstellen", IsChecked = project.AutoLocalSummary };
        var models = new ComboBox { Header = "OpenAI · nach Sprechpausen / final", ItemsSource = PodcastOpenAi.FileModels,
            SelectedItem = PodcastOpenAi.FileModel(project.CloudTranscriptionModel) };
        var streaming = new ComboBox { Header = "OpenAI · Wortstrom", ItemsSource = PodcastOpenAi.StreamingModels,
            SelectedItem = PodcastOpenAi.StreamingModel(project.CloudStreamingModel) };
        var auto = new CheckBox { Content = "OpenAI-Zwischenstand etwa alle 3 Minuten", IsChecked = project.AutoLiveSummary };
        var controls = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = "Preise gelten pro gesendeter Audiominute je Mikrofon. Ohne OpenAI-Freigabe bleibt Audio komplett lokal.", TextWrapping = TextWrapping.Wrap },
            mode, localLive, final, localFinal, autoLocal, cloud, models, streaming, auto,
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
        project.LiveLocalModel = ProjectModel(localLive);
        project.FinalLocalModel = ProjectModel(localFinal);
        project.AutoLocalSummary = autoLocal.IsChecked == true && mode.SelectedIndex > 0;
        project.LiveTranscriptMode = mode.SelectedIndex switch { 1 => "local", 2 => "cloud", 3 => "realtime", _ => "off" };
        project.FinalTranscriptProvider = final.SelectedIndex switch { 1 => "local", 2 => "cloud", _ => "off" };
        project.FinalLocalTranscript = final.SelectedIndex == 1;
        project.CloudTranscriptionModel = ((CloudSpeechModel)models.SelectedItem).Id;
        project.CloudStreamingModel = ((CloudSpeechModel)streaming.SelectedItem).Id;
        project.AutoLiveSummary = project.CloudEnabled && auto.IsChecked == true && mode.SelectedIndex > 0 && !project.AutoLocalSummary;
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
            "local" => $"Nächste Aufnahme · lokal mit {WhisperModels.Find(project.LiveLocalModel ?? AppSettings.Current.WhisperLiveModel)?.DisplayName ?? "Whisper"}",
            "cloud" or "realtime" => "OpenAI für die nächste Aufnahme aktiviert",
            _ => "Gespeicherter Zwischenstand",
        };
        RenderLiveRows(project?.LastLiveTranscript?.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(4)
            ?? Array.Empty<string>());
        LiveSummaryButton.IsEnabled = project?.LastLiveTranscript != null || project?.SummaryMarkdown != null;
    }

    private void BeginLiveSpeech(PodcastProject project)
    {
        int generation = ++_speechGeneration;
        _liveLines.Clear();
        _liveDrafts.Clear();
        _speechError = false;
        _nextSummaryAt = 180;
        ShowSavedLiveSpeech();
        if (project.LiveTranscriptMode == "off") return;
        LiveRows.Children.Clear();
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
            var model = WhisperModels.ResolveInstalled(project.LiveLocalModel ?? AppSettings.Current.WhisperLiveModel,
                WhisperModels.All.Where(WhisperModels.SuitableForLive), useFallback: project.LiveLocalModel == null);
            if (model == null)
            {
                LiveState.Text = "Das lokale Modell fehlt. Installiere Parakeet v3, Tiny oder Base unter Einstellungen.";
                return;
            }
            local = new TranscriptionOptions { ModelPath = model.LocalPath, Language = AppSettings.Current.WhisperLanguage,
                Threads = Math.Clamp(AppSettings.Current.WhisperThreads, 1, model.Engine == SpeechEngine.Parakeet ? 4 : 2), Verbatim = false,
                UseVad = AppSettings.Current.WhisperVad };
            LiveState.Text = $"Lokal · {model.DisplayName} · kurze Sprechabschnitte";
        }
        bool realtime = project.LiveTranscriptMode == "realtime";
        if (key != null) LiveState.Text = realtime ? "OpenAI-Wortstrom · Entwurf wird beim Sprechen aktualisiert"
            : "OpenAI · kurze Sprechabschnitte";
        var lines = new Progress<LiveSpeechLine>(line =>
        {
            if (generation != _speechGeneration || Project != project || (!_stopping && !Recording)) return;
            line = line with { At = line.At + _takeBase };
            if (line.PendingId is { } id)
            {
                if (line.IsPending) _liveDrafts[id] = line;
                else _liveDrafts.Remove(id);
            }
            if (!line.IsPending && !string.IsNullOrWhiteSpace(line.Text)) _liveLines.Add(line);
            RenderLiveRows(_liveLines.TakeLast(12).Concat(_liveDrafts.Values).OrderBy(l => l.At).TakeLast(4).Select(DisplayLiveLine));
            LiveSummaryButton.IsEnabled = _summaryRequest == null && _liveLines.Count > 0;
        });
        var failures = new Progress<string>(message =>
        {
            if (generation != _speechGeneration || Project != project || (!_stopping && !Recording)) return;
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

    private void RenderLiveRows(IEnumerable<string> lines)
    {
        var recent = lines.ToArray();
        LiveRows.Children.Clear();
        for (int i = 0; i < recent.Length; i++)
        {
            bool current = i == recent.Length - 1;
            var text = new TextBlock { Text = recent[i].Trim(), TextWrapping = TextWrapping.Wrap, MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = !Recording,
                Foreground = Ui.ThemeBrush(current ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush") };
            if (current) text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            ToolTipService.SetToolTip(text, recent[i].Trim());
            LiveRows.Children.Add(text);
        }
    }

    private void TickLiveSpeech(double elapsed)
    {
        if (_liveSpeech is { Dropped: > 0 } speech && !_speechError)
            LiveState.Text = $"Live-Erkennung im Rückstand · {speech.Dropped} Abschnitte übersprungen";
        if (Project is not { } project || (!project.AutoLiveSummary && !project.AutoLocalSummary)
            || elapsed < _nextSummaryAt || _summaryRequest != null || _liveLines.Count == 0) return;
        _nextSummaryAt = elapsed + 180;
        _ = UpdateLiveSummaryAsync(cloud: !project.AutoLocalSummary && project.AutoLiveSummary);
    }

    private async void LiveSummary_Click(object sender, RoutedEventArgs e)
    {
        if (Project is not { } project || Busy) return;
        var block = new RichTextBlock { IsTextSelectionEnabled = true };
        PodcastMarkdown.Render(block, project.SummaryMarkdown ?? "Für diese Folge ist noch kein Zwischenstand gespeichert.");
        bool hasText = Recording ? _liveLines.Count > 0 : project.LastLiveTranscript != null;
        var dialog = new ContentDialog { Title = "Zwischenstand",
            Content = new ScrollViewer { Content = block, MaxHeight = 340 },
            PrimaryButtonText = hasText ? "Lokal erstellen" : "",
            SecondaryButtonText = hasText && project.CloudEnabled && OpenAiKey.Exists ? "Mit OpenAI" : "",
            CloseButtonText = "Schließen" };
        var answer = await Ui.ShowDialogAsync(dialog);
        if (answer == ContentDialogResult.None) return;
        bool cloud = answer == ContentDialogResult.Secondary;
        if (cloud && !await Ui.ConfirmAsync("Zwischenstand an OpenAI senden?",
            "Sprecherbezeichnungen, Zeitmarken und der erkannte Text werden gesendet.", "Zusammenfassen")) return;
        if (!await UpdateLiveSummaryAsync(cloud)) return;
        PodcastMarkdown.Render(block, project.SummaryMarkdown ?? "");
        await Ui.ShowDialogAsync(new ContentDialog { Title = "Zwischenstand",
            Content = new ScrollViewer { Content = block, MaxHeight = 380 }, CloseButtonText = "Schließen" });
    }

    private async Task<bool> UpdateLiveSummaryAsync(bool cloud)
    {
        if (Project is not { } project || (cloud && !project.CloudEnabled) || _summaryRequest != null) return false;
        var lines = _liveLines.Count > 0 && Recording ? LiveTranscriptText() : project.LastLiveTranscript;
        if (string.IsNullOrWhiteSpace(lines)) return false;
        using var cts = _summaryRequest = new CancellationTokenSource();
        LiveSummaryButton.IsEnabled = false;
        try
        {
            var entries = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var summary = cloud ? await PodcastOpenAi.SummarizeAsync(OpenAiKey.Require(), entries, cts.Token)
                : await LocalPodcastSummary.SummarizeAsync(entries, cts.Token);
            if (Project != project || cts.IsCancellationRequested) return false;
            var previous = project.SummaryMarkdown;
            project.SummaryMarkdown = summary;
            try { Store.Save(project); }
            catch { project.SummaryMarkdown = previous; throw; }
            return true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return false; }
        catch (Exception ex) { Ui.Error("Zwischenstand fehlgeschlagen", ex); return false; }
        finally
        {
            _summaryRequest = null;
            LiveSummaryButton.IsEnabled = Project == project && (_liveLines.Count > 0 || project.LastLiveTranscript != null || project.SummaryMarkdown != null);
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
        var model = WhisperModels.ResolveInstalled(project.FinalLocalModel ?? settings.WhisperModel, WhisperModels.All,
            useFallback: project.FinalLocalModel == null);
        if (model == null && !cloud)
        {
            App.MainWindow?.ShowError("Lokales Transkript", "Installiere das gewählte Whisper-Modell in den Einstellungen. Die Aufnahme ist gespeichert.");
            return;
        }
        var options = new TranscriptionOptions
        {
            ModelPath = model?.LocalPath ?? "", Language = settings.WhisperLanguage, Threads = Math.Clamp(settings.WhisperThreads, 1, 4),
            Verbatim = settings.WhisperVerbatim, UseVad = settings.WhisperVad,
        };
        using var cts = _finalSpeech = new CancellationTokenSource();
        CancelWork.Visibility = Visibility.Visible;
        try
        {
            if (!cloud && settings.WhisperVad) await WhisperModels.EnsureVadAsync(cts.Token);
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
