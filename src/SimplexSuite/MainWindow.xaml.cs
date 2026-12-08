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
            if (_pendingPage != null)
            {
                var p = _pendingPage;
                _pendingPage = null;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShowPage(p));
            }
        };
        Closed += OnClosed;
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
            if (Studio.Busy || _pages.TryGetValue("editor", out var editor) && editor is VideoPage { Busy: true })
            {
                args.Handled = true;
                ShowMessage("Vorgang läuft", "Warte, bis der Vorgang fertig ist oder brich ihn im Studio ab.", InfoBarSeverity.Informational);
                return;
            }
            if (Studio.Recording)
            {
                args.Handled = true;
                if (!await Ui.ConfirmAsync("Aufnahme beenden?", "Die aktuelle Aufnahme wird gespeichert und das Studio geschlossen.", "Speichern und schließen")) return;
                if (await Studio.FinishRecordingAsync()) { _canClose = true; Close(); }
                return;
            }
            if (_pages.TryGetValue("editor", out editor) && editor is VideoPage { HasUnsavedChanges: true } pending)
            {
                args.Handled = true;
                if (pending.FlushManagedProject()) { _canClose = true; Close(); }
                return;
            }
        }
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
        if (tag is not ("studio" or "editor" or "settings")) tag = "studio";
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
                _ => new StudioPage(),
            };
            _pages[tag] = page;
            ApplyStudioAccent();
        }
        if (page is VideoPage editor) editor.OpenManaged(Studio.Project!, Studio.Store);
        if (!ReferenceEquals(ContentFrame.Content, page)) ContentFrame.Content = page;
        var item = tag == "settings" ? NavView.SettingsItem : tag == "editor" ? EditorNav : StudioNav;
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
