using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PortableLauncher;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LassMalQuatschen", "Portable");
            var version = Assembly.GetExecutingAssembly().GetName().Version!;
            string id = $"{version.ToString(3)}-{Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId:N}";
            bool installing = args is ["--after-podcast-process", _] && int.TryParse(args[1], out _);
            bool checkOnly = args is ["--portable-check"];
            var preferred = Path.Combine(root, "current-version.txt");
            if (!checkOnly && !installing && FindNewer(root, preferred, version) is { } updated)
                return StartStudio(updated, args);

            var target = Path.Combine(root, id);
            var app = Path.Combine(target, "LassMalQuatschenPodcast.exe");
            using var gate = new Mutex(false, $"Local\\PodcastPortable-{id}");
            try { gate.WaitOne(); } catch (AbandonedMutexException) { }
            try
            {
                if (!File.Exists(app))
                {
                    Directory.CreateDirectory(root);
                    string staging = Path.Combine(root, $".extract-{id}-{Guid.NewGuid():N}");
                    try
                    {
                        using var data = Assembly.GetExecutingAssembly().GetManifestResourceStream("PodcastStudio.zip")
                            ?? throw new InvalidDataException("Die Portable-Datei enthält kein Programmpaket.");
                        using var zip = new ZipArchive(data, ZipArchiveMode.Read);
                        zip.ExtractToDirectory(staging);
                        if (!File.Exists(Path.Combine(staging, "LassMalQuatschenPodcast.exe")) ||
                            !File.Exists(Path.Combine(staging, "ffmpeg", "ffmpeg.exe")))
                            throw new InvalidDataException("Das Programmpaket ist unvollständig.");
                        Directory.Move(staging, target);
                    }
                    finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                }
            }
            finally { gate.ReleaseMutex(); }
            if (checkOnly) return 0;
            if (installing)
            {
                int pid = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
                try
                {
                    using var previous = Process.GetProcessById(pid);
                    if (!previous.WaitForExit(30000)) throw new InvalidOperationException("Die vorherige Podcast-Version wird noch ausgeführt.");
                }
                catch (ArgumentException) { }
                string marker = Path.Combine(root, ".current-" + Guid.NewGuid().ToString("N"));
                try
                {
                    File.WriteAllText(marker, id);
                    File.Move(marker, preferred, overwrite: true);
                }
                finally { File.Delete(marker); }
                args = Array.Empty<string>();
            }
            return StartStudio(app, args);
        }
        catch (Exception e)
        {
            if (args is not ["--portable-check"])
                MessageBox(0, e.Message, "Lass mal quatschen Podcast", 0x10);
            return 1;
        }
    }

    private static string? FindNewer(string root, string pointer, Version current)
    {
        if (!File.Exists(pointer)) return null;
        var id = File.ReadAllText(pointer).Trim();
        var parts = id.Split('-', 2);
        if (parts.Length != 2 || !Guid.TryParseExact(parts[1], "N", out _) ||
            !Version.TryParse(parts[0], out var version) || version.Build < 0 || !string.Equals(version.ToString(3), parts[0], StringComparison.Ordinal) ||
            version <= new Version(current.Major, current.Minor, current.Build)) return null;
        var exe = Path.Combine(root, id, "LassMalQuatschenPodcast.exe");
        return File.Exists(exe) ? exe : null;
    }

    private static int StartStudio(string app, string[] args)
    {
        var start = new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app)! };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var studio = Process.Start(start) ?? throw new InvalidOperationException("Das Podcast-Studio konnte nicht geöffnet werden.");
        return 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint window, string text, string title, uint type);
}
