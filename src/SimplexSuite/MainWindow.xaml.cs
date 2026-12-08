using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Core.Common;
using SimplexSuite.Pages;

namespace SimplexSuite;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, Page> _pages = new();
    public nint Hwnd { get; }

    public MainWindow()
    {
        InitializeComponent();
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico")); } catch { }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min(1500, (int)(area.Width * 0.92)), h = Math.Min(960, (int)(area.Height * 0.92));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter op) op.Maximize();

        ApplyTheme(AppSettings.Current.Theme);
        ApplyBackdrop(AppSettings.Current.Backdrop);
        ShowPage("studio");
        NavView.Loaded += (_, _) =>
        {
            if (NavView.SettingsItem is NavigationViewItem s) { s.Content = "Einstellungen"; ToolTipService.SetToolTip(s, "Einstellungen"); }
            SetStudioNavigationEnabled(!Studio.Busy && !Studio.Recording);
            if (_pendingFile is { } file)
            {
                _pendingFile = null;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => OpenFile(file));
            }
            if (!AppSettings.Current.OnboardingDone && _pendingFile == null)
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ShowOnboarding);
            if (_pendingPage != null)
            {
                var p = _pendingPage;
                _pendingPage = null;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShowPage(p));
            }
        };
        Closed += OnClosed;
        Services.TranscriptionJobs.Init(DispatcherQueue);
        Background = new Services.BackgroundMode(this);
    }

    /// <summary>Infobereich und Mini-Fenster, wenn das Studio im Hintergrund weiterarbeitet.</summary>
    internal Services.BackgroundMode Background { get; }
    internal VideoPage? Editor => _pages.TryGetValue("editor", out var page) ? page as VideoPage : null;

    /// <summary>Hintergrundarbeit ist fertig, das Fenster war geschlossen: Programm beenden.</summary>
    internal void ExitFromBackground()
    {
        if (Studio.Recording || Studio.Busy) return;
        Editor?.FlushManagedProject();
        _canClose = true;
        Close();
    }

    /// <summary>„Beenden“ aus dem Infobereich: Aufnahme sichern, Transkription später fortsetzen.</summary>
    internal async Task ConfirmExitAsync()
    {
        bool transcribing = Services.TranscriptionJobs.IsRunning;
        string message = Studio.Recording
            ? "Die Aufnahme wird jetzt gespeichert und das Studio beendet."
            : transcribing ? "Die Transkription wird angehalten und beim nächsten Start an derselben Stelle fortgesetzt." : "Das Studio wird beendet.";
        if (!await Ui.ConfirmAsync("Studio beenden?", message, "Beenden")) return;
        if (Studio.Recording && !await Studio.FinishRecordingAsync()) return;
        if (Editor is { Busy: true })
        {
            ShowMessage("Vorgang läuft", "Warte, bis der Export fertig ist, oder brich ihn im Schnitt ab.", InfoBarSeverity.Informational);
            return;
        }
        Editor?.FlushManagedProject();
        _canClose = true;
        Close();
    }

    internal async Task CheckStudioLayoutAsync(string report)
    {
        try
        {
            if (AppWindow.Presenter is not OverlappedPresenter presenter)
                throw new InvalidOperationException("Das Fenster hat keinen Desktop-Presenter.");
            presenter.Maximize();
            string maximized = await Studio.CheckViewportAsync();
            presenter.Restore();
            AppWindow.Resize(new Windows.Graphics.SizeInt32(920, 740));
            await Task.Delay(350);
            string restored = await Studio.CheckViewportAsync();
            File.WriteAllText(report, $"OK Maximiert: {maximized}; Fenster: {restored}");
        }
        catch (Exception ex) { File.WriteAllText(report, ex.ToString()); }
    }

    internal StudioPage Studio => (StudioPage)_pages["studio"];
    private bool _canClose;

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        if (!_canClose)
        {
            if (Background.HasWork)
            {
                // Aufnahme, Export oder Transkription laufen weiter – im Infobereich mit Mini-Fenster.
                args.Handled = true;
                Editor?.FlushManagedProject();
                Background.HideToTray();
                return;
            }
            if (_pages.TryGetValue("editor", out var editor) && editor is VideoPage { HasUnsavedChanges: true } pending)
            {
                args.Handled = true;
                if (pending.FlushManagedProject()) { _canClose = true; Close(); }
                return;
            }
        }
        Background.Dispose();
        foreach (var page in _pages.Values) (page as IDisposable)?.Dispose();
        AppPaths.CleanupTemp();
    }

    internal bool RestartAfterUpdate(string launcher)
    {
        if (Studio.Busy || Studio.Recording) return false;
        if (_pages.TryGetValue("editor", out var page) && page is VideoPage editor &&
            (editor.Busy || editor.HasUnsavedChanges && !editor.FlushManagedProject())) return false;

        var info = new System.Diagnostics.ProcessStartInfo(launcher) { UseShellExecute = false };
        info.ArgumentList.Add("--after-podcast-process");
        info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var next = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("Das Update konnte nicht gestartet werden.");
        _canClose = true;
        Close();
        return true;
    }

    /// <summary>Startet das Studio neu (z. B. nach dem Wechsel des Datenordners).</summary>
    internal bool RestartApp()
    {
        if (Studio.Busy || Studio.Recording) return false;
        if (_pages.TryGetValue("editor", out var page) && page is VideoPage editor &&
            (editor.Busy || editor.HasUnsavedChanges && !editor.FlushManagedProject())) return false;
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Der Programmpfad ist unbekannt.");
        var info = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        info.ArgumentList.Add("--wait-for=" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var next = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("Das Studio konnte nicht neu gestartet werden.");
        _canClose = true;
        Close();
        return true;
    }

    internal void SetStudioNavigationEnabled(bool enabled)
    {
        EditorNav.IsEnabled = enabled && _pages.TryGetValue("studio", out var page) && page is StudioPage { Project: not null };
        ProjectsNav.IsEnabled = enabled;
        TranscribeNav.IsEnabled = enabled;
        if (NavView.SettingsItem is NavigationViewItem settings) settings.IsEnabled = enabled;
    }

    internal void ReleaseEditor()
    {
        if (_pages.Remove("editor", out var page)) (page as IDisposable)?.Dispose();
    }

    internal void ApplyStudioAccent()
    {
        if (_pages.TryGetValue("studio", out var studio) && studio is StudioPage recorder) recorder.ApplyStudioAccent();
        if (_pages.TryGetValue("editor", out var editor) && editor is VideoPage video) video.ApplyStudioAccent();
    }

    public void ApplyTheme(string theme)
    {
        RootGrid.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        bool dark = RootGrid.ActualTheme == ElementTheme.Dark
                    || (theme == "Dark")
                    || (theme == "System" && Application.Current.RequestedTheme == ApplicationTheme.Dark);
        if (theme == "Light") dark = false;
        tb.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonHoverBackgroundColor = dark ? Windows.UI.Color.FromArgb(0x15, 255, 255, 255) : Windows.UI.Color.FromArgb(0x10, 0, 0, 0);
        tb.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(0x80, 255, 255, 255) : Windows.UI.Color.FromArgb(0x80, 0, 0, 0);
    }

    public void ApplyBackdrop(string kind)
    {
        SystemBackdrop = kind switch
        {
            "MicaAlt" => MicaController.IsSupported() ? new MicaBackdrop { Kind = MicaKind.BaseAlt } : new DesktopAcrylicBackdrop(),
            "Acrylic" => new DesktopAcrylicBackdrop(),
            "None" => null,
            _ => MicaController.IsSupported() ? new MicaBackdrop { Kind = MicaKind.Base } : new DesktopAcrylicBackdrop(),
        };
        RootGrid.Background = SystemBackdrop == null
            ? (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"]
            : null;
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = args.IsSettingsSelected ? "settings" : (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "studio";
        ShowPage(tag);
    }

    private void ShowPage(string tag)
    {
        if (_pages.TryGetValue("studio", out var current) && current is StudioPage { Recording: true } or StudioPage { Busy: true })
            tag = "studio";
        if (tag == "editor" && (!_pages.TryGetValue("studio", out current) || current is not StudioPage { Project: not null }))
            tag = "studio";
        if (tag is not ("studio" or "editor" or "settings" or "projects" or "transcribe")) tag = "studio";
        if (ContentFrame.Content is VideoPage oldEditor && tag != "editor" && !oldEditor.Suspend())
        {
            if (!ReferenceEquals(NavView.SelectedItem, EditorNav)) NavView.SelectedItem = EditorNav;
            return;
        }
        if (!_pages.TryGetValue(tag, out var page))
        {
            page = tag switch
            {
                "editor" => new VideoPage(),
                "settings" => new SettingsPage(),
                "projects" => new ProjectsPage(),
                "transcribe" => new TranscribePage(),
                _ => new StudioPage(),
            };
            _pages[tag] = page;
            ApplyStudioAccent();
        }
        if (page is VideoPage editor) editor.OpenManaged(Studio.Project!, Studio.Store);
        if (!ReferenceEquals(ContentFrame.Content, page)) ContentFrame.Content = page;
        var item = tag switch
        {
            "settings" => NavView.SettingsItem,
            "editor" => EditorNav,
            "projects" => ProjectsNav,
            "transcribe" => TranscribeNav,
            _ => (object)StudioNav,
        };
        if (!ReferenceEquals(NavView.SelectedItem, item)) NavView.SelectedItem = item;
    }

    private string? _pendingPage;
    private string? _pendingFile;

    public void Navigate(string tag)
    {
        if (!NavView.IsLoaded) { _pendingPage = tag; return; }
        ShowPage(tag);
    }

    public void OpenFile(string path)
    {
        if (!NavView.IsLoaded) { _pendingFile = path; return; }
        Navigate("studio");
        _ = Studio.ImportAsync(path, video: true);
    }

    private bool _wasMaximized;

    /// <summary>Legt eine Ansicht über das ganze Fenster (Bühne, Einrichtung) – optional im Vollbild.</summary>
    internal void ShowOverlay(UIElement element, bool fullScreen)
    {
        if (RootGrid.Children.Contains(element)) return;
        Grid.SetRowSpan((FrameworkElement)element, 2);
        RootGrid.Children.Add(element);
        if (fullScreen)
        {
            _wasMaximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        if (element is Control control) control.Focus(FocusState.Programmatic);
    }

    internal void HideOverlay(UIElement element)
    {
        RootGrid.Children.Remove(element);
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (_wasMaximized && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
        }
    }

    /// <summary>Einrichtungsassistent (beim ersten Start oder aus den Einstellungen).</summary>
    internal void ShowOnboarding()
    {
        if (RootGrid.Children.OfType<Controls.OnboardingView>().Any()) return;
        var view = new Controls.OnboardingView();
        view.Finished += page =>
        {
            HideOverlay(view);
            AppSettings.Current.OnboardingDone = true;
            AppSettings.Current.Save();
            if (page != null) Navigate(page);
        };
        ShowOverlay(view, fullScreen: false);
    }

    public void ShowMessage(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        GlobalInfo.Title = title;
        GlobalInfo.Message = message;
        GlobalInfo.Severity = severity;
        GlobalInfo.IsOpen = true;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(severity == InfoBarSeverity.Error ? 12 : 5);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => GlobalInfo.IsOpen = false;
        timer.Start();
    }

    public void ShowError(string title, string message) => ShowMessage(title, message, InfoBarSeverity.Error);
}

public interface IClosableEditor
{
    bool HasUnsavedChanges { get; }
    void DiscardChanges();
}
