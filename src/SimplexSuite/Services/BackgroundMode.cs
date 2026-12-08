using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SimplexSuite.Controls;
using SimplexSuite.Core.Common;

namespace SimplexSuite.Services;

/// <summary>
/// Hintergrundbetrieb: Wird das Fenster während einer Aufnahme oder Transkription geschlossen oder minimiert,
/// läuft alles weiter – mit Symbol im Infobereich und einem kleinen Bild-in-Bild-Fenster, das immer im Vordergrund bleibt.
/// </summary>
internal sealed class BackgroundMode : IDisposable
{
    private readonly MainWindow _main;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private TrayIcon? _tray;
    private MiniStatusWindow? _mini;
    private bool _miniDismissed;
    private bool _exiting;

    public BackgroundMode(MainWindow main)
    {
        _main = main;
        _timer.Tick += (_, _) => Tick();
        _main.AppWindow.Changed += (_, e) =>
        {
            if (e.DidPresenterChange || e.DidSizeChange || e.DidVisibilityChange) UpdateMini();
        };
        TranscriptionJobs.Changed += UpdateMini;
    }

    /// <summary>Fenster ist zugeklickt, das Programm läuft nur noch im Infobereich.</summary>
    public bool Hidden { get; private set; }

    public bool Minimized => _main.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    public bool HasWork
    {
        get
        {
            var studio = _main.Studio;
            return studio.Recording || studio.Busy || _main.Editor is { Busy: true } || TranscriptionJobs.IsRunning || Pages.TranscribePage.Running;
        }
    }

    public void HideToTray()
    {
        Hidden = true;
        _miniDismissed = false;
        EnsureTray();
        _main.AppWindow.Hide();
        ShowMini();
        _tray?.ShowBalloon("Läuft im Hintergrund weiter",
            _main.Studio.Recording ? "Die Aufnahme läuft weiter. Über das Symbol neben der Uhr kommst du zurück ins Studio."
                : "Die Transkription läuft weiter. Über das Symbol neben der Uhr kommst du zurück ins Studio.");
        _timer.Start();
    }

    public void Restore()
    {
        Hidden = false;
        _main.AppWindow.Show();
        if (_main.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        _main.Activate();
        CloseMini();
        _tray?.Dispose();
        _tray = null;
    }

    /// <summary>Meldung: im Fenster, oder als Windows-Benachrichtigung, wenn das Fenster nicht sichtbar ist.</summary>
    public void Notify(string title, string message)
    {
        if ((Hidden || Minimized) && _tray != null) _tray.ShowBalloon(title, message);
        else _main.ShowMessage(title, message);
    }

    private void UpdateMini()
    {
        if (_exiting) return;
        bool want = HasWork && (Hidden || Minimized);
        if (!Hidden && !Minimized) _miniDismissed = false;
        if (want && !_miniDismissed) ShowMini();
        else if (!want && !Hidden) CloseMini();
        if (want || Hidden) _timer.Start();
    }

    private void Tick()
    {
        if (_exiting) return;
        _mini?.Refresh();
        if (_tray != null) _tray.Tooltip = StatusLine();
        if (Hidden && !HasWork)
        {
            // Alles erledigt, während das Fenster zu war: sauber beenden.
            _exiting = true;
            _timer.Stop();
            CloseMini();
            _main.ExitFromBackground();
            return;
        }
        if (!Hidden && !Minimized && _mini == null) _timer.Stop();
        else if (!HasWork && !Hidden) { CloseMini(); _timer.Stop(); }
    }

    internal string StatusLine()
    {
        var studio = _main.Studio;
        if (studio.Recording) return $"● Aufnahme {TimeFormat.Format(studio.RecordingSeconds, false)} – Lass mal quatschen";
        if (TranscriptionJobs.Running is { Tracker: { } tracker } job)
            return $"Transkription {tracker.Fraction:P0} · {job.ProjectName}";
        if (studio.Busy) return "Aufnahme wird gespeichert …";
        if (_main.Editor?.BusyStatus is { } busy) return busy;
        return "Lass mal quatschen Podcast";
    }

    private void EnsureTray()
    {
        if (_tray != null) return;
        try
        {
            _tray = new TrayIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), StatusLine());
            _tray.Activated += Restore;
            _tray.AddMenuItem("Studio öffnen", Restore);
            _tray.AddMenuItem("Mini-Fenster anzeigen", () => { _miniDismissed = false; ShowMini(); });
            _tray.AddMenuItem("Kapitelmarke setzen", () => _main.Studio.AddMarkerFromBackground());
            _tray.AddMenuItem("-", () => { });
            _tray.AddMenuItem("Beenden …", () => { Restore(); _ = _main.ConfirmExitAsync(); });
        }
        catch (Exception ex)
        {
            _tray = null;
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void ShowMini()
    {
        if (_mini != null) { _mini.Refresh(); return; }
        try
        {
            _mini = new MiniStatusWindow(this, _main);
            _mini.Dismissed += () => { _miniDismissed = true; _mini = null; };
            _mini.Activate();
        }
        catch (Exception ex)
        {
            _mini = null;
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void CloseMini()
    {
        var mini = _mini;
        _mini = null;
        mini?.CloseQuietly();
    }

    public void Dispose()
    {
        _exiting = true;
        _timer.Stop();
        TranscriptionJobs.Changed -= UpdateMini;
        CloseMini();
        _tray?.Dispose();
        _tray = null;
    }
}

/// <summary>Kleines Statusfenster (Bild-in-Bild), das über allen anderen Fenstern liegt.</summary>
internal sealed class MiniStatusWindow : Window
{
    private readonly BackgroundMode _owner;
    private readonly MainWindow _main;
    private readonly StackPanel _recording = new() { Spacing = 6 };
    private readonly TextBlock _clock = new() { FontFamily = new FontFamily("Consolas"), FontSize = 30, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _speaking = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _level = new() { Maximum = 1, MinHeight = 4 };
    private readonly Ellipse _dot = new() { Width = 12, Height = 12, Fill = new SolidColorBrush(Colors.Red), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _work = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly TranscriptionStatusCard _transcription = new(compact: true);
    private readonly Button _stop = new() { MinHeight = 36 };
    private bool _closingQuietly;
    private int _blink;

    public event Action? Dismissed;

    public MiniStatusWindow(BackgroundMode owner, MainWindow main)
    {
        _owner = owner;
        _main = main;
        Title = "Lass mal quatschen · läuft";
        try { AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico")); } catch { }
        SystemBackdrop = MicaController.IsSupported() ? new MicaBackdrop { Kind = MicaKind.BaseAlt } : new DesktopAcrylicBackdrop();
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsResizable = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = true;

        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        int width = (int)(400 * scale), height = (int)(300 * scale);
        var area = DisplayArea.GetFromWindowId(main.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + area.Width - width - (int)(16 * scale),
            area.Y + area.Height - height - (int)(16 * scale), width, height));

        _stop.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new FontIcon { Glyph = "", FontSize = 13 }, new TextBlock { Text = "Stoppen & speichern" } },
        };
        _stop.Click += async (_, _) =>
        {
            _stop.IsEnabled = false;
            try { await _main.Studio.FinishRecordingAsync(); }
            finally { _stop.IsEnabled = true; Refresh(); }
        };
        var marker = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 }, MinHeight = 36 };
        ToolTipService.SetToolTip(marker, "Kapitelmarke setzen");
        marker.Click += (_, _) => _main.Studio.AddMarkerFromBackground();

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _dot, new TextBlock { Text = "Aufnahme läuft", FontWeight = FontWeights.SemiBold } } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _stop, marker } };
        _recording.Children.Add(head);
        _recording.Children.Add(_clock);
        _recording.Children.Add(_level);
        _recording.Children.Add(_speaking);
        _recording.Children.Add(buttons);
        _speaking.Foreground = _work.Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _level.Foreground = Ui.StudioAccentBrush ?? Ui.ThemeBrush("AccentFillColorDefaultBrush");

        var open = new Button { Content = "Studio öffnen", HorizontalAlignment = HorizontalAlignment.Stretch, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        open.Click += (_, _) => _owner.Restore();
        var root = new StackPanel { Spacing = 12, Padding = new Thickness(16, 12, 16, 16), Children = { _recording, _work, _transcription, open } };
        var content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (main.Content is FrameworkElement mainRoot) content.RequestedTheme = mainRoot.ActualTheme;
        Content = content;

        AppWindow.Closing += (_, e) =>
        {
            if (_closingQuietly) return;
            // Schließen des Mini-Fensters beendet nichts – die Arbeit läuft im Infobereich weiter.
            Dismissed?.Invoke();
        };
        Refresh();
    }

    public void Refresh()
    {
        var studio = _main.Studio;
        bool recording = studio.Recording;
        _recording.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (recording)
        {
            _clock.Text = TimeFormat.Format(studio.RecordingSeconds, false);
            _speaking.Text = studio.SpeakingSummary;
            _level.Value = studio.PeakLevel;
            _dot.Opacity = ++_blink % 4 < 2 ? 1 : 0.35;
        }
        string? work = !recording && studio.Busy ? studio.WorkStatus : _main.Editor?.BusyStatus;
        _work.Text = work ?? "";
        _work.Visibility = string.IsNullOrEmpty(work) ? Visibility.Collapsed : Visibility.Visible;
        _transcription.Refresh();
        Title = _owner.StatusLine();
    }

    public void CloseQuietly()
    {
        _closingQuietly = true;
        try { Close(); } catch { }
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
