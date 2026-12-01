using SimplexSuite.Core.Common;

namespace SimplexSuite.Core.Transcription;

public sealed record WhisperModelInfo(string FileName, string DisplayName, int SizeMb, string RamHint, string Description)
{
    public string Url => "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + FileName;
    public string LocalPath => Path.Combine(AppPaths.ModelsDir, FileName);
    public bool IsInstalled => File.Exists(LocalPath) && new FileInfo(LocalPath).Length > SizeMb * 1024L * 1024 * 8 / 10;
}

public static class WhisperModels
{
    public static readonly IReadOnlyList<WhisperModelInfo> All = new[]
    {
        new WhisperModelInfo("ggml-tiny-q5_1.bin", "Tiny (Q5)", 31, "≈ 0,4 GB RAM", "Kleiner Download für die Live-Vorschau"),
        new WhisperModelInfo("ggml-tiny.bin", "Tiny", 75, "≈ 0,4 GB RAM", "Sehr schnell, für Entwürfe"),
        new WhisperModelInfo("ggml-base.bin", "Base", 142, "≈ 0,5 GB RAM", "Schnell, gute Grundqualität"),
        new WhisperModelInfo("ggml-small.bin", "Small", 466, "≈ 1 GB RAM", "Ausgewogen – empfohlen für ältere PCs"),
        new WhisperModelInfo("ggml-large-v3-turbo-q5_0.bin", "Large v3 Turbo (Q5)", 547, "≈ 1,5 GB RAM", "Beste Qualität für 8-GB-PCs – empfohlen"),
        new WhisperModelInfo("ggml-medium.bin", "Medium", 1462, "≈ 2,6 GB RAM", "Sehr genau, langsamer"),
        new WhisperModelInfo("ggml-large-v3-turbo.bin", "Large v3 Turbo", 1549, "≈ 3 GB RAM", "Höchste Genauigkeit, ab 16 GB RAM"),
    };

    public static WhisperModelInfo? Find(string fileName) => All.FirstOrDefault(m => m.FileName == fileName);

    public static bool SuitableForLive(WhisperModelInfo model) =>
        model.FileName.StartsWith("ggml-tiny", StringComparison.Ordinal) || model.FileName == "ggml-base.bin";

    public static WhisperModelInfo? ResolveInstalled(string? selected, IEnumerable<WhisperModelInfo> candidates, bool useFallback = true)
    {
        var available = candidates.Where(model => model.IsInstalled).ToArray();
        return available.FirstOrDefault(model => model.FileName == selected) ?? (useFallback ? available.FirstOrDefault() : null);
    }

    public static IEnumerable<WhisperModelInfo> Installed => All.Where(m => m.IsInstalled);

    public static async Task DownloadAsync(WhisperModelInfo model, IProgress<ModelDownload>? progress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromHours(2));
        var token = timeout.Token;
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LassMalQuatschen/2.1");
        using var resp = await http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        var tmp = model.LocalPath + ".part";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        double last = 0;
        long read = 0;
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                int n;
                while ((n = await src.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                    read += n;
                    double seconds = watch.Elapsed.TotalSeconds;
                    if (seconds - last >= 0.25)
                    {
                        last = seconds;
                        progress?.Report(new ModelDownload(read, total, read / seconds));
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if ((total.HasValue && read != total.Value) || read < model.SizeMb * 1024L * 1024 * 8 / 10)
                throw new InvalidDataException("Der Download ist unvollständig.");
            File.Move(tmp, model.LocalPath, true);
            progress?.Report(new ModelDownload(read, read, read / Math.Max(0.1, watch.Elapsed.TotalSeconds)));
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static void Delete(WhisperModelInfo model)
    {
        if (File.Exists(model.LocalPath)) File.Delete(model.LocalPath);
    }

    public static readonly IReadOnlyList<(string Code, string Name)> Languages = new[]
    {
        ("auto", "Automatisch erkennen"), ("de", "Deutsch"), ("en", "Englisch"), ("fr", "Französisch"), ("es", "Spanisch"),
        ("it", "Italienisch"), ("nl", "Niederländisch"), ("pl", "Polnisch"), ("pt", "Portugiesisch"), ("tr", "Türkisch"),
        ("ru", "Russisch"), ("uk", "Ukrainisch"), ("cs", "Tschechisch"), ("sv", "Schwedisch"), ("da", "Dänisch"),
        ("no", "Norwegisch"), ("fi", "Finnisch"), ("el", "Griechisch"), ("hu", "Ungarisch"), ("ro", "Rumänisch"),
        ("ar", "Arabisch"), ("zh", "Chinesisch"), ("ja", "Japanisch"), ("ko", "Koreanisch"), ("hi", "Hindi"),
    };
}

public sealed record ModelDownload(long ReceivedBytes, long? TotalBytes, double BytesPerSecond);
