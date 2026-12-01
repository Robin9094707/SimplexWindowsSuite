using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace SimplexSuite.Services;

internal sealed record PortableRelease(Version Version, Uri Download, long Size, string Digest);

internal static class PodcastUpdates
{
    private const string Repository = "Robin9094707/SimplexWindowsSuite";
    private const long MaximumBytes = 1024L * 1024 * 1024;
    public static string UpdateFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LassMalQuatschen", "Updates");

    public static async Task<PortableRelease?> LatestAsync(CancellationToken ct)
    {
        using var http = Client(TimeSpan.FromSeconds(15));
        using var response = await http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var release = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = release.RootElement;
        string? tag = root.GetProperty("tag_name").GetString();
        if (tag == null || !Version.TryParse(tag.TrimStart('v'), out var version) || version.Build < 0 || version.Revision >= 0)
            return null;
        string expected = $"LassMalQuatschen-Portable-{version.ToString(3)}-x64.exe";
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != expected) continue;
            var url = $"https://github.com/{Repository}/releases/download/{tag}/{expected}";
            if (asset.GetProperty("browser_download_url").GetString() != url)
                throw new InvalidDataException("Der GitHub-Downloadlink entspricht dem Release nicht.");
            var digest = asset.TryGetProperty("digest", out var hash) ? hash.GetString() : null;
            long bytes = asset.GetProperty("size").GetInt64();
            if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !digest.AsSpan(7).ToString().All(Uri.IsHexDigit) || bytes is < 1 or > MaximumBytes)
                throw new InvalidDataException("Das Release hat keine gültige SHA-256-Prüfsumme oder Dateigröße.");
            return new PortableRelease(version, new Uri(url), bytes, digest[7..]);
        }
        return null;
    }

    public static async Task<string> DownloadAsync(PortableRelease release, IProgress<double> progress, CancellationToken ct)
    {
        string directory = Directory.CreateDirectory(Path.Combine(UpdateFolder, release.Version.ToString(3))).FullName;
        string destination = Path.Combine(directory, "LassMalQuatschen-Portable.exe");
        string partial = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".part");
        using var http = Client(TimeSpan.FromMinutes(2));
        using var request = await http.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, ct);
        request.EnsureSuccessStatusCode();
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = await request.Content.ReadAsStreamAsync(ct);
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                long total = 0;
                long lastPublished = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, ct)) > 0)
                {
                    total += count;
                    if (total > release.Size) throw new InvalidDataException("Die Updatedatei ist größer als angekündigt.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    if (total - lastPublished >= 1048576)
                    {
                        progress.Report((double)total / release.Size);
                        lastPublished = total;
                    }
                }
                if (total != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Die Updatedatei ist unvollständig oder ihre Prüfsumme weicht ab.");
            }
            File.Move(partial, destination, overwrite: true);
            progress.Report(1);
            return destination;
        }
        finally { File.Delete(partial); }
    }

    public static async Task VerifyPackageAsync(string launcher, CancellationToken ct)
    {
        var info = new ProcessStartInfo(launcher) { UseShellExecute = false };
        info.ArgumentList.Add("--portable-check");
        using var check = Process.Start(info) ?? throw new InvalidOperationException("Das Portable-Paket konnte nicht gestartet werden.");
        await check.WaitForExitAsync(ct);
        if (check.ExitCode != 0) throw new InvalidDataException("Das heruntergeladene Portable-Paket konnte nicht entpackt werden.");
    }

    private static HttpClient Client(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LassMalQuatschen/Update");
        return client;
    }
}
