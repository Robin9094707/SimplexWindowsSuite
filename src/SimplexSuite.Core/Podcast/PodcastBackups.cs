using System.Text.Json;
using System.Text.Json.Serialization;
using SimplexSuite.Core.Common;

namespace SimplexSuite.Core.Podcast;

/// <summary>
/// Wo die Podcast-Daten liegen und wohin gesichert wird. Die Angaben stehen bewusst getrennt vom Datenordner
/// (im lokalen App-Ordner), damit der Datenordner selbst verschoben werden kann.
/// </summary>
public sealed class DataLocation
{
    public string? DataFolder { get; set; }
    public string? BackupFolder { get; set; }
    public bool AutoBackup { get; set; } = true;
    /// <summary>Sicherung nach Aufnahmen ab dieser Länge (Minuten).</summary>
    public int BackupAfterMinutes { get; set; } = 10;
    public int KeepBackups { get; set; } = 20;
    public bool BackupMedia { get; set; } = true;
    public DateTimeOffset? LastBackup { get; set; }

    [JsonIgnore] public string PodcastRoot => string.IsNullOrWhiteSpace(DataFolder) ? DefaultPodcastRoot : DataFolder!;
    [JsonIgnore] public string BackupRoot => string.IsNullOrWhiteSpace(BackupFolder) ? DefaultBackupRoot : BackupFolder!;

    public static string DefaultPodcastRoot => Path.Combine(AppPaths.DataRoot, "Podcast");
    public static string DefaultBackupRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Lass mal quatschen", "Sicherungen");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static string? _fileOverride;
    private static string FilePath => _fileOverride ?? Path.Combine(AppPaths.DataRoot, "Datenspeicherung.json");
    private static DataLocation? _current;
    public static DataLocation Current => _current ??= Load();

    /// <summary>Nur für Tests: eigene Ablage der Einstellungen.</summary>
    public static void UseFile(string? path) { _fileOverride = path; _current = null; }

    public static DataLocation Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<DataLocation>(File.ReadAllText(FilePath), Options) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, FilePath, true);
    }

    /// <summary>
    /// Kopiert alle Podcast-Daten in einen neuen Ordner (vorhandene gleiche Dateien werden übersprungen)
    /// und stellt den neuen Ort ein. Die alten Dateien bleiben als Rückfallebene liegen.
    /// </summary>
    public async Task MoveDataAsync(string target, IProgress<double>? progress, CancellationToken ct)
    {
        var source = Path.GetFullPath(PodcastRoot);
        target = Path.GetFullPath(target);
        if (string.Equals(source.TrimEnd(Path.DirectorySeparatorChar), target.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return;
        if (target.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Der neue Datenordner darf nicht im bisherigen Datenordner liegen.");
        Directory.CreateDirectory(target);
        if (Directory.Exists(source))
            await FileCopy.MirrorAsync(source, target, progress, ct, skip: name => name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).ConfigureAwait(false);
        DataFolder = target;
        Save();
    }
}

public sealed record BackupProject(Guid Id, string Name, int MediaFiles);

public sealed class BackupManifest
{
    public DateTimeOffset Created { get; set; }
    public string Reason { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public List<BackupProject> Projects { get; set; } = new();
    /// <summary>Relative Pfade im Medienarchiv, auf die diese Sicherung verweist.</summary>
    public List<string> Media { get; set; } = new();
    public long Bytes { get; set; }
    [JsonIgnore] public string Folder { get; set; } = "";
    [JsonIgnore] public string Title => $"{Created.ToLocalTime():dd.MM.yyyy HH:mm} · {Reason}";
}

/// <summary>
/// Versionierte Sicherungen: Projektdateien je Sicherung, Audio und Video einmalig in einem gemeinsamen Medienarchiv
/// (Aufnahmen ändern sich nicht, daher wird jede Datei nur einmal kopiert).
/// </summary>
public static class PodcastBackups
{
    private const string ManifestName = "Sicherung.json";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string SnapshotsFolder(string root) => Path.Combine(root, "Sicherungen");
    public static string ArchiveFolder(string root) => Path.Combine(root, "Medienarchiv");

    public static async Task<BackupManifest> CreateAsync(PodcastProjects store, string backupRoot, string reason,
        IEnumerable<Guid>? onlyProjects, bool includeMedia, int keep, IProgress<double>? progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var created = DateTimeOffset.Now;
            var safeReason = string.Concat(reason.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
            var folder = Path.Combine(SnapshotsFolder(backupRoot), $"{created:yyyy-MM-dd_HH-mm-ss} {safeReason}".Trim());
            var partial = folder + ".unfertig";
            Directory.CreateDirectory(partial);
            var manifest = new BackupManifest
            {
                Created = created, Reason = reason,
                AppVersion = typeof(PodcastBackups).Assembly.GetName().Version?.ToString(3) ?? "",
            };
            try
            {
                var filter = onlyProjects?.ToHashSet();
                var projects = store.List().Where(p => filter == null || filter.Contains(p.Id)).ToArray();
                if (File.Exists(store.PreferencesFile)) File.Copy(store.PreferencesFile, Path.Combine(partial, "Studio.json"), true);
                var archive = ArchiveFolder(backupRoot);
                int done = 0;
                foreach (var info in projects)
                {
                    ct.ThrowIfCancellationRequested();
                    var projectFile = store.ProjectFile(info.Id);
                    if (!File.Exists(projectFile)) continue;
                    var target = Directory.CreateDirectory(Path.Combine(partial, "Projekte", info.Id.ToString("N"))).FullName;
                    File.Copy(projectFile, Path.Combine(target, "Podcast.json"), true);
                    int files = 0;
                    if (includeMedia)
                    {
                        var media = Path.Combine(store.ProjectDirectory(info.Id), "Medien");
                        if (Directory.Exists(media))
                        {
                            foreach (var file in Directory.EnumerateFiles(media))
                            {
                                ct.ThrowIfCancellationRequested();
                                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                                var relative = Path.Combine(info.Id.ToString("N"), Path.GetFileName(file));
                                var copy = Path.Combine(archive, relative);
                                long length = new FileInfo(file).Length;
                                if (!File.Exists(copy) || new FileInfo(copy).Length != length)
                                    await FileCopy.CopyAsync(file, copy, ct).ConfigureAwait(false);
                                manifest.Media.Add(relative.Replace('\\', '/'));
                                manifest.Bytes += length;
                                files++;
                            }
                        }
                    }
                    manifest.Projects.Add(new BackupProject(info.Id, info.Name, files));
                    done++;
                    progress?.Report(done / (double)Math.Max(1, projects.Length));
                }
                File.WriteAllText(Path.Combine(partial, ManifestName), JsonSerializer.Serialize(manifest, Options));
                Directory.Move(partial, folder);
                manifest.Folder = folder;
            }
            catch
            {
                try { Directory.Delete(partial, true); } catch (IOException) { }
                throw;
            }
            Prune(backupRoot, keep);
            progress?.Report(1);
            return manifest;
        }
        finally { Gate.Release(); }
    }

    public static IReadOnlyList<BackupManifest> List(string backupRoot)
    {
        var folder = SnapshotsFolder(backupRoot);
        if (!Directory.Exists(folder)) return Array.Empty<BackupManifest>();
        var result = new List<BackupManifest>();
        foreach (var dir in Directory.EnumerateDirectories(folder))
        {
            var file = Path.Combine(dir, ManifestName);
            if (!File.Exists(file)) continue;
            try
            {
                var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(file), Options);
                if (manifest == null) continue;
                manifest.Folder = dir;
                result.Add(manifest);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        return result.OrderByDescending(m => m.Created).ToArray();
    }

    /// <summary>Behält die neuesten Sicherungen und entfernt Archivdateien, auf die keine Sicherung mehr verweist.</summary>
    public static void Prune(string backupRoot, int keep)
    {
        keep = Math.Max(1, keep);
        var all = List(backupRoot);
        foreach (var old in all.Skip(keep))
        {
            try { Directory.Delete(old.Folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var referenced = all.Take(keep).SelectMany(m => m.Media).Select(m => m.Replace('/', Path.DirectorySeparatorChar))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var archive = ArchiveFolder(backupRoot);
        if (!Directory.Exists(archive)) return;
        foreach (var file in Directory.EnumerateFiles(archive, "*", SearchOption.AllDirectories).ToArray())
        {
            var relative = Path.GetRelativePath(archive, file);
            if (referenced.Contains(relative)) continue;
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Stellt Projekte aus einer Sicherung wieder her. Der aktuelle Stand eines vorhandenen Projekts bleibt als
    /// „Podcast.vor-Wiederherstellung.json“ erhalten. Fehlende Mediendateien werden aus dem Archiv zurückkopiert.
    /// </summary>
    public static async Task<int> RestoreAsync(PodcastProjects store, BackupManifest backup, string backupRoot,
        IEnumerable<Guid>? onlyProjects, IProgress<double>? progress, CancellationToken ct)
    {
        var filter = onlyProjects?.ToHashSet();
        var projects = backup.Projects.Where(p => filter == null || filter.Contains(p.Id)).ToArray();
        int done = 0;
        foreach (var project in projects)
        {
            ct.ThrowIfCancellationRequested();
            var saved = Path.Combine(backup.Folder, "Projekte", project.Id.ToString("N"), "Podcast.json");
            if (!File.Exists(saved)) continue;
            var target = store.ProjectFile(project.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target)) File.Copy(target, Path.Combine(Path.GetDirectoryName(target)!, "Podcast.vor-Wiederherstellung.json"), true);
            var prefix = project.Id.ToString("N") + "/";
            foreach (var relative in backup.Media.Where(m => m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                var source = Path.Combine(ArchiveFolder(backupRoot), relative.Replace('/', Path.DirectorySeparatorChar));
                var destination = Path.Combine(store.MediaDirectory(project.Id), Path.GetFileName(relative));
                if (File.Exists(source) && (!File.Exists(destination) || new FileInfo(destination).Length != new FileInfo(source).Length))
                    await FileCopy.CopyAsync(source, destination, ct).ConfigureAwait(false);
            }
            File.Copy(saved, target + ".restore", true);
            File.Move(target + ".restore", target, true);
            done++;
            progress?.Report(done / (double)Math.Max(1, projects.Length));
        }
        return done;
    }
}

internal static class FileCopy
{
    public static async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + ".kopie";
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, true))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
                await input.CopyToAsync(output, 1 << 20, ct).ConfigureAwait(false);
            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(source));
            File.Move(temp, destination, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static async Task MirrorAsync(string source, string target, IProgress<double>? progress, CancellationToken ct, Func<string, bool>? skip = null)
    {
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(f => skip == null || !skip(f)).ToArray();
        long total = Math.Max(1, files.Sum(f => new FileInfo(f).Length)), copied = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            long length = new FileInfo(file).Length;
            if (!File.Exists(destination) || new FileInfo(destination).Length != length)
                await CopyAsync(file, destination, ct).ConfigureAwait(false);
            copied += length;
            progress?.Report(copied / (double)total);
        }
    }
}
