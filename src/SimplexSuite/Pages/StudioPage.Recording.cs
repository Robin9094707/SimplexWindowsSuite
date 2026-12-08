using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

/// <summary>Kapitelmarken, Countdown, Soundcheck und Speicherplatz-Wächter des Aufnahmestudios.</summary>
public sealed partial class StudioPage
{
    private readonly List<double> _takeMarkers = new();
    private CancellationTokenSource? _countdown;
    private DateTime _nextDiskCheck;
    private string _diskText = "";
    private bool _diskWarned;
    private bool _checkingLevels;

    private int BitDepth => _settings.BitDepth >= 24 ? 24 : 16;

    private void ShowRecordingOptions()
    {
        BitDepthBox.SelectedIndex = BitDepth == 24 ? 0 : 1;
        CountdownBox.SelectedIndex = _settings.Countdown switch { <= 0 => 0, <= 3 => 1, _ => 2 };
    }

    private void ReadRecordingOptions()
    {
        if (BitDepthBox.SelectedIndex >= 0) _settings.BitDepth = BitDepthBox.SelectedIndex == 0 ? 24 : 16;
        if (CountdownBox.SelectedIndex >= 0) _settings.Countdown = CountdownBox.SelectedIndex switch { 0 => 0, 1 => 3, _ => 5 };
    }

    /// <summary>Zählt vor dem Start herunter. Ein erneuter Klick auf „Aufnahme“ bricht ab.</summary>
    private async Task<bool> CountdownAsync()
    {
        int seconds = Math.Clamp(_settings.Countdown, 0, 10);
        if (seconds == 0) return true;
        using var cts = _countdown = new CancellationTokenSource();
        RecordLabel.Text = "Countdown abbrechen";
        try
        {
            for (int i = seconds; i > 0; i--)
            {
                ClockText.Text = i.ToString();
                StatusText.Text = $"Aufnahme startet in {i} …";
                await Task.Delay(1000, cts.Token);
            }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        finally
        {
            _countdown = null;
            UpdateControls();
        }
    }

    private void Marker_Click(object sender, RoutedEventArgs e) => AddTakeMarker();

    // Für Mini-Fenster und Infobereich
    internal double RecordingSeconds => _capture is { } take ? _takeBase + take.Elapsed : 0;
    internal string SpeakingSummary => SpeakingNow.Text;
    internal string? WorkStatus => Busy ? StatusText.Text : null;
    internal float PeakLevel
    {
        get
        {
            if (_capture is not { } take) return 0;
            float peak = 0;
            for (int i = 0; i < _rows.Count; i++) peak = Math.Max(peak, take.Peak(i));
            return peak;
        }
    }

    internal void AddMarkerFromBackground()
    {
        AddTakeMarker();
        if (_capture != null && !_stopping)
            App.MainWindow?.Background.Notify("Kapitelmarke gesetzt", $"Kapitel bei {TimeFormat.Format(RecordingSeconds, false)}");
    }

    private void AddTakeMarker()
    {
        if (_capture is not { } take || _stopping) return;
        double at = take.Elapsed;
        if (_takeMarkers.Count > 0 && at - _takeMarkers[^1] < 1) return;
        _takeMarkers.Add(at);
        int number = (Project?.Timeline.Markers.Count ?? 0) + _takeMarkers.Count;
        MarkerLabel.Text = $"Kapitelmarke ({_takeMarkers.Count})";
        Ui.Success("Kapitelmarke gesetzt", $"Kapitel {number} bei {TimeFormat.Format(_takeBase + at, false)} · im Schnitt umbenennen.");
    }

    private void StoreTakeMarkers(PodcastProject project)
    {
        int number = project.Timeline.Markers.Count;
        foreach (var at in _takeMarkers)
            project.Timeline.AddMarker(_takeBase + at, $"Kapitel {++number}");
        _takeMarkers.Clear();
    }

    /// <summary>Freier Speicher im Projektordner und daraus die verbleibende Aufnahmezeit.</summary>
    private void TickDisk(PodcastCapture take)
    {
        if (DateTime.UtcNow < _nextDiskCheck || Project == null) return;
        _nextDiskCheck = DateTime.UtcNow.AddSeconds(2);
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(Store.ProjectDirectory(Project.Id)));
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            long free = drive.AvailableFreeSpace;
            long rate = Math.Max(1, take.BytesPerSecond);
            var remaining = TimeSpan.FromSeconds(Math.Min(free / (double)rate, 359999));
            string time = remaining.TotalHours >= 1 ? $"{(int)remaining.TotalHours} h {remaining.Minutes} min" : $"{remaining.Minutes} min";
            _diskText = $"Speicher reicht für ca. {time} · {free / 1e9:0.0} GB frei";
            if (remaining < TimeSpan.FromMinutes(15) && !_diskWarned)
            {
                _diskWarned = true;
                App.MainWindow?.ShowError("Speicher wird knapp", $"Auf {root} ist nur noch Platz für etwa {time} Aufnahme. Bitte bald stoppen oder Platz schaffen.");
            }
        }
        catch { _diskText = ""; }
    }

    private string RecordingStatus(PodcastCapture take)
    {
        var parts = new List<string> { "Aufnahme läuft", BitDepth == 24 ? "24 Bit" : "16 Bit" };
        if (_diskText.Length > 0) parts.Add(_diskText);
        if (_takeMarkers.Count > 0) parts.Add($"{_takeMarkers.Count} Kapitelmarken");
        if (take.Errors.Count > 0) parts.Add(string.Join(" · ", take.Errors));
        return string.Join(" · ", parts);
    }

    private async void Soundcheck_Click(object sender, RoutedEventArgs e)
    {
        if (Recording || Busy || _checkingLevels) return;
        var mics = _settings.ActiveHost.Mics.Select((mic, i) => (Slot: i, Mic: mic))
            .Where(m => m.Mic.DeviceId != null).ToArray();
        if (mics.Length == 0)
        {
            await Ui.InfoAsync("Soundcheck", "Wähle zuerst mindestens ein Mikrofon aus.");
            return;
        }
        _checkingLevels = true;
        SoundcheckButton.IsEnabled = RecordButton.IsEnabled = false;
        StatusText.Text = "Soundcheck · bitte alle nacheinander normal laut sprechen und einmal lachen …";
        WorkBar.Visibility = Visibility.Visible;
        try
        {
            var progress = new Progress<(int Slot, float Peak, double Progress)>(p =>
            {
                if (p.Slot < _rows.Count) _rows[p.Slot].Meter.Value = p.Peak * 100;
                StatusText.Text = $"Soundcheck · {Math.Max(0, 8 - p.Progress * 8):0} s · alle nacheinander sprechen und einmal lachen …";
            });
            var reports = await PodcastCapture.CheckLevelsAsync(mics.Select(m => (m.Slot, m.Mic.DeviceId!)).ToArray(),
                TimeSpan.FromSeconds(8), progress, CancellationToken.None);
            var panel = new StackPanel { Spacing = 12 };
            foreach (var (slot, mic) in mics)
            {
                var report = reports.TryGetValue(slot, out var r) ? r : new LevelReport(-140, -140, -140, 0, LevelVerdict.NoSignal);
                string icon = report.Verdict switch
                {
                    LevelVerdict.Good => "✅", LevelVerdict.Hot => "🟠", LevelVerdict.TooQuiet => "🔉", _ => "⛔",
                };
                panel.Children.Add(new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = $"{icon}  {slot + 1} · {mic.Name}", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                        new TextBlock { Text = report.Advice, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = report.Summary + (report.ClippedSamples > 0 ? $" · {report.ClippedSamples} Samples übersteuert" : ""),
                            FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap },
                    },
                });
            }
            panel.Children.Add(new TextBlock
            {
                Text = "Ziel: Sprache etwa −18 dBFS, Spitzen nicht über −6 dBFS. Den Gain stellst du am Mikrofon, Interface oder in den Windows-Soundeinstellungen ein.",
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
            });
            await Ui.ShowDialogAsync(new ContentDialog
            {
                Title = "Soundcheck-Ergebnis",
                Content = new ScrollViewer { Content = panel, MaxHeight = 480 },
                CloseButtonText = "Fertig",
            });
        }
        catch (Exception ex) { Ui.Error("Soundcheck", ex); }
        finally
        {
            _checkingLevels = false;
            WorkBar.Visibility = Visibility.Collapsed;
            foreach (var row in _rows) row.Meter.Value = 0;
            UpdateControls();
        }
    }
}

public sealed partial class StudioPage
{
    /// <summary>Gründlicher Mikrofontest mit Note und Tipps (nichts wird gespeichert).</summary>
    private async void MicAssistant_Click(object sender, RoutedEventArgs e)
    {
        if (Recording || Busy || _checkingLevels) return;
        var mics = _settings.ActiveHost.Mics.Select((mic, i) => (Slot: i, Name: mic.Name, DeviceId: mic.DeviceId))
            .Where(m => m.DeviceId != null).Select(m => (m.Slot, m.Name, DeviceId: m.DeviceId!)).ToArray();
        if (mics.Length == 0)
        {
            await Ui.InfoAsync("Mikrofon-Assistent", "Wähle zuerst mindestens ein Mikrofon aus.");
            return;
        }
        _checkingLevels = true;
        UpdateControls();
        try
        {
            using var view = new Controls.MicrophoneAssistantView(mics);
            await Ui.ShowDialogAsync(new ContentDialog
            {
                Title = "Mikrofon-Assistent",
                Content = new ScrollViewer { Content = view, MaxHeight = 600, Padding = new Thickness(0, 0, 12, 0) },
                CloseButtonText = "Fertig",
            });
        }
        catch (Exception ex) { Ui.Error("Mikrofon-Assistent", ex); }
        finally
        {
            _checkingLevels = false;
            UpdateControls();
        }
    }
}
