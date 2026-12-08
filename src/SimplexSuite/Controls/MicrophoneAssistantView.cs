using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;

namespace SimplexSuite.Controls;

/// <summary>
/// Geführter Mikrofontest: erst Stille (Rauschen, Brummen, Rauschunterdrückung), dann Sprechen (Pegel, Abstand,
/// Übersteuern, Klang). Am Ende eine Note und konkrete Tipps je Befund.
/// </summary>
internal sealed class MicrophoneAssistantView : UserControl, IDisposable
{
    private const double SilenceSeconds = 5, SpeechSeconds = 12;
    private readonly IReadOnlyList<(int Slot, string Name, string DeviceId)> _mics;
    private readonly ComboBox _mic = new() { Header = "Mikrofon", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _step = new() { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _instruction = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _meter = new() { Maximum = 1, Height = 10 };
    private readonly ProgressBar _time = new() { Maximum = 1 };
    private readonly Border _readText = new() { Padding = new Thickness(14), CornerRadius = new CornerRadius(8), Visibility = Visibility.Collapsed };
    private readonly StackPanel _result = new() { Spacing = 10 };
    private readonly Button _start = new() { Content = "Test starten" };
    private readonly Button _again = new() { Content = "Nochmal testen", Visibility = Visibility.Collapsed };
    private readonly Button _next = new() { Content = "Nächstes Mikrofon", Visibility = Visibility.Collapsed };
    private CancellationTokenSource? _run;

    private const string ReadAloud =
        "„Willkommen zu einer neuen Folge! Heute sprechen wir über Pläne, Pannen und schöne Zufälle. " +
        "Sechs zischende Schlangen saßen auf zwei spitzen Steinen. Und jetzt einmal kurz lachen – ha ha ha!“";

    public MicrophoneAssistantView(IReadOnlyList<(int Slot, string Name, string DeviceId)> mics)
    {
        _mics = mics;
        foreach (var mic in mics) _mic.Items.Add($"{mic.Slot + 1} · {mic.Name}");
        _mic.SelectedIndex = 0;
        _start.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _start.Click += async (_, _) => await RunAsync();
        _again.Click += async (_, _) => await RunAsync();
        _next.Click += async (_, _) =>
        {
            _mic.SelectedIndex = (_mic.SelectedIndex + 1) % _mics.Count;
            await RunAsync();
        };
        _readText.Background = Ui.ThemeBrush("LayerFillColorDefaultBrush");
        _readText.Child = new TextBlock { Text = ReadAloud, TextWrapping = TextWrapping.Wrap, FontSize = 17, FontStyle = Windows.UI.Text.FontStyle.Italic };
        _instruction.Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _step.Text = "Gründlicher Mikrofontest";
        _instruction.Text = "Der Test dauert etwa 20 Sekunden: erst " + SilenceSeconds + " Sekunden ganz still sein, dann einen kurzen Text vorlesen. " +
                            "Setz dich so hin wie bei der Aufnahme und stell Kopfhörer leise. Es wird nichts gespeichert.";
        _meter.Visibility = _time.Visibility = Visibility.Collapsed;
        Content = new StackPanel
        {
            Spacing = 12, Width = 520,
            Children =
            {
                _mic, _step, _instruction, _readText,
                new StackPanel { Spacing = 4, Children = { _meter, _time } },
                _result,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _start, _again, _next } },
            },
        };
    }

    private async Task RunAsync()
    {
        if (_mics.Count == 0 || _run != null) return;
        var mic = _mics[Math.Max(0, _mic.SelectedIndex)];
        _run = new CancellationTokenSource();
        var analyzer = new MicrophoneAnalyzer();
        _start.Visibility = _again.Visibility = _next.Visibility = Visibility.Collapsed;
        _mic.IsEnabled = false;
        _result.Children.Clear();
        _meter.Visibility = _time.Visibility = Visibility.Visible;
        try
        {
            // 1. Stille
            _step.Text = "1 / 2 · Bitte ganz still sein";
            _instruction.Text = "Nicht sprechen, nicht tippen. Gemessen werden Grundrauschen, Brummen und ob eine Rauschunterdrückung eingreift.";
            _readText.Visibility = Visibility.Collapsed;
            await Task.Delay(800, _run.Token);
            await MeasureAsync(mic.DeviceId, SilenceSeconds, analyzer, _run.Token);

            // 2. Sprechen
            analyzer.RecordingSpeech = true;
            _step.Text = "2 / 2 · Jetzt vorlesen – so laut wie im Podcast";
            _instruction.Text = "Lies den Text in normaler Podcast-Lautstärke vor und lach am Ende einmal kurz.";
            _readText.Visibility = Visibility.Visible;
            await MeasureAsync(mic.DeviceId, SpeechSeconds, analyzer, _run.Token);

            var report = await Task.Run(() => analyzer.Analyze(), _run.Token);
            ShowReport(mic.Name, report);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _step.Text = "Test nicht möglich";
            _instruction.Text = "Das Mikrofon konnte nicht geöffnet werden: " + ex.Message;
        }
        finally
        {
            _run?.Dispose();
            _run = null;
            _mic.IsEnabled = true;
            _meter.Visibility = _time.Visibility = Visibility.Collapsed;
            _readText.Visibility = Visibility.Collapsed;
            _again.Visibility = Visibility.Visible;
            _next.Visibility = _mics.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private Task MeasureAsync(string device, double seconds, MicrophoneAnalyzer analyzer, CancellationToken ct)
    {
        var progress = new Progress<(float Peak, double Progress)>(p =>
        {
            _meter.Value = Math.Clamp((MicrophoneAnalyzer.Db(p.Peak) + 60) / 60, 0, 1);
            _time.Value = p.Progress;
        });
        return PodcastCapture.MeasureAsync(device, TimeSpan.FromSeconds(seconds), samples => analyzer.Add(samples), progress, ct);
    }

    private void ShowReport(string name, MicCheckReport report)
    {
        _step.Text = $"{name}: {report.Grade}";
        _instruction.Text = report.Summary;
        var score = new ProgressBar { Maximum = 100, Value = report.Score, Height = 8 };
        score.Foreground = Ui.ThemeBrush(report.Score >= 75 ? "SystemFillColorSuccessBrush" : report.Score >= 45 ? "SystemFillColorCautionBrush" : "SystemFillColorCriticalBrush");
        _result.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children =
            {
                new TextBlock { Text = report.Score.ToString(), FontSize = 40, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4, Width = 300,
                    Children = { new TextBlock { Text = "von 100 Punkten", Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") }, score } },
            },
        });
        foreach (var finding in report.Findings)
        {
            string icon = finding.Severity switch
            {
                MicCheckSeverity.Good => "✅", MicCheckSeverity.Hint => "💡", MicCheckSeverity.Warning => "🟠", _ => "⛔",
            };
            _result.Children.Add(new Border
            {
                Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(6), Background = Ui.ThemeBrush("LayerFillColorDefaultBrush"),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = $"{icon}  {finding.Title}", FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = finding.Advice, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                    },
                },
            });
        }
        _result.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
            Text = "Richtwerte: Sprache −20 bis −14 dBFS, Spitzen unter −3 dBFS, mindestens 45 dB Abstand zum Grundrauschen, Bandbreite über 12 kHz.",
        });
    }

    public void Dispose() => _run?.Cancel();
}
