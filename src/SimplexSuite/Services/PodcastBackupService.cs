using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Services;

/// <summary>Automatische Sicherungen: täglich beim Start und nach großen Aufnahmesitzungen. Läuft im Hintergrund.</summary>
internal static class PodcastBackupService
{
    private static Task? _running;
    public static bool IsRunning => _running is { IsCompleted: false };
    public static event Action<string>? StatusChanged;

    public static string StatusText
    {
        get
        {
            var location = DataLocation.Current;
            if (IsRunning) return "Sicherung läuft …";
            if (location.LastBackup is not { } last) return location.AutoBackup ? "Noch keine Sicherung · automatische Sicherung ist an" : "Noch keine Sicherung";
            var age = DateTimeOffset.Now - last;
            string when = age.TotalMinutes < 2 ? "gerade eben" : age.TotalHours < 1 ? $"vor {age.TotalMinutes:0} Min."
                : age.TotalDays < 1 ? $"vor {age.TotalHours:0} Std." : $"am {last.ToLocalTime():dd.MM.yyyy}";
            return $"Zuletzt gesichert {when}";
        }
    }

    /// <summary>Tägliche Sicherung, wenn die letzte älter als 24 Stunden ist.</summary>
    public static void RunDailyIfDue(PodcastProjects store)
    {
        var location = DataLocation.Current;
        if (!location.AutoBackup || (location.LastBackup is { } last && DateTimeOffset.Now - last < TimeSpan.FromHours(24))) return;
        if (store.List().Count == 0) return;
        Start(store, "Tägliche Sicherung", null);
    }

    /// <summary>Nach einer großen Aufnahmesitzung das Projekt mit allen Aufnahmen sichern.</summary>
    public static void AfterRecording(PodcastProjects store, Guid project, double seconds)
    {
        var location = DataLocation.Current;
        if (!location.AutoBackup || seconds < location.BackupAfterMinutes * 60) return;
        Start(store, "Nach der Aufnahme", new[] { project });
    }

    public static Task<BackupManifest> RunNowAsync(PodcastProjects store, string reason, IProgress<double>? progress, CancellationToken ct)
    {
        var location = DataLocation.Current;
        var task = RunAsync(store, reason, null, location, progress, ct);
        _running = task;
        return task;
    }

    private static void Start(PodcastProjects store, string reason, IEnumerable<Guid>? projects)
    {
        if (IsRunning) return;
        var location = DataLocation.Current;
        _running = Task.Run(async () =>
        {
            try { await RunAsync(store, reason, projects, location, null, CancellationToken.None); }
            catch (Exception ex)
            {
                App.MainWindow?.DispatcherQueue.TryEnqueue(() =>
                    App.MainWindow?.ShowError("Automatische Sicherung", $"{ex.Message}\nSicherungsordner: {location.BackupRoot}"));
            }
        });
    }

    private static async Task<BackupManifest> RunAsync(PodcastProjects store, string reason, IEnumerable<Guid>? projects,
        DataLocation location, IProgress<double>? progress, CancellationToken ct)
    {
        Notify();
        try
        {
            var result = await PodcastBackups.CreateAsync(store, location.BackupRoot, reason, projects, location.BackupMedia,
                location.KeepBackups, progress, ct).ConfigureAwait(false);
            location.LastBackup = result.Created;
            location.Save();
            return result;
        }
        finally { Notify(); }
    }

    private static void Notify()
    {
        App.MainWindow?.DispatcherQueue.TryEnqueue(() => StatusChanged?.Invoke(StatusText));
    }
}
