using Microsoft.UI.Xaml;
using SimplexSuite.Core.Common;

namespace SimplexSuite;

public partial class App : Application
{
    private Mutex? _instance;
    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, e) => e.SetObserved();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { File.AppendAllText(Path.Combine(AppPaths.DataRoot, "error.log"), $"[{DateTime.Now:u}] ABSTURZ {e.ExceptionObject}\n\n"); }
            catch { }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Neustart nach dem Verschieben des Datenordners: warten, bis die vorige Instanz beendet ist.
        var wait = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--wait-for=", StringComparison.Ordinal));
        if (wait != null && int.TryParse(wait["--wait-for=".Length..], out int previous))
        {
            try { using var old = System.Diagnostics.Process.GetProcessById(previous); old.WaitForExit(20000); }
            catch (ArgumentException) { }
        }
        _instance = new Mutex(true, @"Local\LebenshilfePodcastStudio", out bool firstInstance);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LebenshilfePodcastStudio.Show");
        if (!firstInstance)
        {
            // Läuft schon (evtl. im Infobereich): das vorhandene Fenster nach vorne holen.
            show.Set();
            Exit();
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Activate();
        var window = MainWindow;
        new Thread(() =>
        {
            while (show.WaitOne())
                window.DispatcherQueue.TryEnqueue(() => window.Background.Restore());
        }) { IsBackground = true, Name = "Zweiter Start" }.Start();
        if (Environment.GetEnvironmentVariable("PODCAST_LAYOUT_REPORT") is { Length: > 0 } report)
            _ = MainWindow.CheckStudioLayoutAsync(report);
        var args2 = Environment.GetCommandLineArgs().Skip(1).ToList();
        var page = args2.FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
        if (page != null) MainWindow.Navigate(page[7..].ToLowerInvariant());
        var cmd = args2.FirstOrDefault(File.Exists);
        if (cmd != null) MainWindow.OpenFile(cmd);
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            File.AppendAllText(Path.Combine(AppPaths.DataRoot, "error.log"), $"[{DateTime.Now:u}] {e.Exception}\n\n");
            MainWindow?.ShowError("Unerwarteter Fehler", e.Exception.Message);
        }
        catch { }
    }
}
