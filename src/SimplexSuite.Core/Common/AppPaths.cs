namespace SimplexSuite.Core.Common;

/// <summary>Zentrale Pfade der Anwendung (portabel, ohne Paketidentität).</summary>
public static class AppPaths
{
    public static string DataRoot { get; } = Ensure(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimplexSuite"));

    public static string ModelsDir => Ensure(Path.Combine(DataRoot, "models"));
    private static readonly string ProcessTemp = Path.Combine(Path.GetTempPath(), "LassMalQuatschen", $"{Environment.ProcessId}-{Guid.NewGuid():N}");
    public static string TempDir => Ensure(ProcessTemp);
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");

    public static string NewTempFile(string extension)
    {
        if (!extension.StartsWith('.')) extension = "." + extension;
        return Path.Combine(TempDir, Guid.NewGuid().ToString("N") + extension);
    }

    public static string NewTempDir()
    {
        return Ensure(Path.Combine(TempDir, Guid.NewGuid().ToString("N")));
    }

    public static void CleanupTemp()
    {
        try { if (Directory.Exists(ProcessTemp)) Directory.Delete(ProcessTemp, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
