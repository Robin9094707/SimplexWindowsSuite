using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Transcription;

namespace SimplexSuite.Controls;

/// <summary>
/// Misst kurz Prozessor und Arbeitsspeicher, schlägt passende Sprachmodelle vor und lädt sie auf Wunsch herunter.
/// </summary>
internal sealed class HardwareCheckPanel : UserControl
{
    private readonly ComboBox _language = new() { Header = "Hauptsprache deiner Podcasts", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ProgressRing _ring = new() { IsActive = false, Width = 28, Height = 28 };
    private readonly TextBlock _tier = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _facts = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _reasons = new() { Spacing = 4 };
    private readonly CheckBox _speakers = new() { Content = "Sprechererkennung mitladen (≈ 31 MB) – erkennt in fertigen Podcasts, wer spricht" };
    private readonly Button _apply = new() { Content = "Empfehlung übernehmen & Modelle laden", IsEnabled = false };
    private readonly ProgressBar _bar = new() { Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private HardwareInfo? _hardware;
    private ModelRecommendation? _recommendation;
    private CancellationTokenSource? _download;

    /// <summary>Wird ausgelöst, wenn die Empfehlung übernommen und alles geladen ist.</summary>
    public event Action? Applied;
    public bool Downloading => _download != null;

    public HardwareCheckPanel()
    {
        _facts.Foreground = _status.Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        foreach (var (code, name) in WhisperModels.Languages.Where(l => l.Code != "auto"))
            _language.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        _language.SelectedItem = _language.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == AppSettings.Current.WhisperLanguage) ?? _language.Items[0];
        _language.SelectionChanged += (_, _) => Recommend();
        _speakers.IsChecked = true;
        _speakers.Click += (_, _) => Recommend();
        _apply.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _apply.Click += async (_, _) => await ApplyAsync();
        var measure = new Button { Content = "Erneut messen" };
        measure.Click += async (_, _) => await MeasureAsync();
        Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _ring, _tier } },
                _facts, _language, _reasons, _speakers,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _apply, measure } },
                _bar, _status,
            },
        };
        Loaded += async (_, _) => { if (_hardware == null) await MeasureAsync(); };
    }

    private string Language => (_language.SelectedItem as ComboBoxItem)?.Tag as string ?? "de";

    public async Task MeasureAsync()
    {
        _ring.IsActive = true;
        _tier.Text = "Leistung wird gemessen …";
        _facts.Text = "Dauert etwa eine Sekunde. Der Prozessor rechnet kurz eine Testaufgabe, wie sie Sprachmodelle nutzen.";
        _apply.IsEnabled = false;
        try
        {
            var cpu = CpuName();
            _hardware = await Task.Run(() => HardwareAdvisor.Measure(TimeSpan.FromSeconds(1.2), cpu));
            AppSettings.Current.MeasuredGflops = _hardware.Gflops;
            AppSettings.Current.Save();
            Recommend();
        }
        catch (Exception ex) { _tier.Text = "Messung nicht möglich"; _facts.Text = ex.Message; }
        finally { _ring.IsActive = false; }
    }

    private static string? CpuName()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (key?.GetValue("ProcessorNameString") as string)?.Trim();
        }
        catch { return null; }
    }

    private void Recommend()
    {
        if (_hardware is not { } hw) return;
        _recommendation = HardwareAdvisor.Recommend(hw, Language);
        _tier.Text = hw.TierName;
        _facts.Text = (hw.CpuName != null ? hw.CpuName + " · " : "") + $"{hw.Cores} Threads · {hw.RamGb:0.#} GB RAM · {hw.Gflops:0} GFLOPS";
        _reasons.Children.Clear();
        foreach (var reason in _recommendation.Reasons.Skip(1))
            _reasons.Children.Add(new TextBlock { Text = "• " + reason, TextWrapping = TextWrapping.Wrap });
        _reasons.Children.Add(new TextBlock
        {
            Text = $"Geschätzt: eine Stunde Podcast in etwa {HardwareAdvisor.Duration(3600 / _recommendation.FinalSpeed)}.",
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
        });
        _speakers.Visibility = _recommendation.SpeakerDetection ? Visibility.Visible : Visibility.Collapsed;
        long bytes = Missing().Sum(m => (long)m.SizeMb * 1024 * 1024) + (_speakers.IsChecked == true && !SpeakerDiarization.IsInstalled ? SpeakerDiarization.DownloadBytes : 0);
        _apply.Content = bytes > 0 ? $"Empfehlung übernehmen & {bytes / 1e6:0} MB laden" : "Empfehlung übernehmen";
        _apply.IsEnabled = !Downloading;
    }

    private IEnumerable<WhisperModelInfo> Missing() =>
        _recommendation == null ? Array.Empty<WhisperModelInfo>() : new[] { _recommendation.Final, _recommendation.Live }.Distinct().Where(m => !m.IsInstalled);

    private async Task ApplyAsync()
    {
        if (_recommendation is not { } rec || Downloading) return;
        var settings = AppSettings.Current;
        settings.WhisperLanguage = Language;
        settings.WhisperModel = rec.Final.FileName;
        settings.WhisperLiveModel = rec.Live.FileName;
        settings.WhisperThreads = rec.Threads;
        settings.DetectSpeakers = _speakers.IsChecked == true;
        settings.Save();
        _download = new CancellationTokenSource();
        _apply.IsEnabled = false;
        _bar.Visibility = Visibility.Visible;
        try
        {
            foreach (var model in Missing().ToArray())
            {
                _status.Text = $"{model.DisplayName} wird geladen …";
                await WhisperModels.DownloadAsync(model, Progress(model.DisplayName), _download.Token);
            }
            if (_speakers.IsChecked == true && !SpeakerDiarization.IsInstalled)
                await SpeakerDiarization.DownloadAsync(Progress("Sprechererkennung"), _download.Token);
            _status.Text = "✓ Alles bereit. Die Modelle kannst du jederzeit in den Einstellungen ändern oder entfernen.";
            Applied?.Invoke();
        }
        catch (OperationCanceledException) { _status.Text = "Download abgebrochen."; }
        catch (Exception ex) { _status.Text = "⚠ " + ex.Message; }
        finally
        {
            _download.Dispose();
            _download = null;
            _bar.Visibility = Visibility.Collapsed;
            Recommend();
        }
    }

    private IProgress<ModelDownload> Progress(string name) => new Progress<ModelDownload>(d =>
    {
        _bar.IsIndeterminate = d.TotalBytes is not > 0;
        if (d.TotalBytes is > 0) _bar.Value = d.ReceivedBytes / (double)d.TotalBytes.Value;
        _status.Text = $"{name}: {d.ReceivedBytes / 1e6:0} MB" + (d.TotalBytes is > 0 ? $" von {d.TotalBytes.Value / 1e6:0} MB" : "") + $" · {d.BytesPerSecond / 1e6:0.0} MB/s";
    });

    public void Cancel() => _download?.Cancel();
}
