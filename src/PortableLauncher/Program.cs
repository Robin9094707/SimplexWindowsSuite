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
            if (args is ["--portable-check"]) return 0;
            var start = new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = target };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var studio = Process.Start(start) ?? throw new InvalidOperationException("Das Podcast-Studio konnte nicht geöffnet werden.");
            return 0;
        }
        catch (Exception e)
        {
            if (args is not ["--portable-check"])
                MessageBox(0, e.Message, "Lass mal quatschen Podcast", 0x10);
            return 1;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint window, string text, string title, uint type);
}
