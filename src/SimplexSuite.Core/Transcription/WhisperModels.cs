using SimplexSuite.Core.Common;

namespace SimplexSuite.Core.Transcription;

/// <summary>Lokale Erkennungs-Engine eines Modells.</summary>
public enum SpeechEngine { Whisper, Parakeet }

/// <summary>Eine Datei eines mehrteiligen Modells mit exakter Größe.</summary>
public sealed record ModelPart(string Name, long Bytes);

public sealed record WhisperModelInfo(string FileName, string DisplayName, int SizeMb, string RamHint, string Description)
{
    public SpeechEngine Engine { get; init; } = SpeechEngine.Whisper;
    /// <summary>Basisadresse für die Dateien. Ohne Angabe: offizielle whisper.cpp-Modelle.</summary>
    public string? BaseUrl { get; init; }
    /// <summary>Mehrteilige Modelle (z. B. Parakeet: Encoder, Decoder, Joiner, Tokens) liegen in einem eigenen Ordner.</summary>
    public IReadOnlyList<ModelPart> Parts { get; init; } = Array.Empty<ModelPart>();
    /// <summary>Kurzbezeichnung der Stärken (wird in Auswahllisten gezeigt).</summary>
    public string? Badge { get; init; }

    public string Url => (BaseUrl ?? "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/") + FileName;
    public string LocalPath => Path.Combine(AppPaths.ModelsDir, FileName);
    public bool IsMultiPart => Parts.Count > 0;

    public bool IsInstalled => IsMultiPart
        ? Parts.All(p => File.Exists(Path.Combine(LocalPath, p.Name)) && new FileInfo(Path.Combine(LocalPath, p.Name)).Length == p.Bytes)
        : File.Exists(LocalPath) && new FileInfo(LocalPath).Length > SizeMb * 1024L * 1024 * 8 / 10;

    public string ListName => Badge == null ? DisplayName : $"{DisplayName} · {Badge}";
}

public static class WhisperModels
{
    private const string ParakeetBase = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/main/";

    /// <summary>NVIDIA Parakeet TDT 0.6B v3: 25 europäische Sprachen inkl. Deutsch, mit Satzzeichen und Wortzeiten.</summary>
    public static readonly WhisperModelInfo Parakeet = new("parakeet-tdt-0.6b-v3-int8", "Parakeet v3 (NVIDIA)", 670, "≈ 1,4 GB RAM",
        "Neueste Spitzenklasse: sehr schnell auf der CPU, Satzzeichen und Wortzeiten, 25 europäische Sprachen")
    {
        Engine = SpeechEngine.Parakeet,
        BaseUrl = ParakeetBase,
        Badge = "Top · schnell",
        Parts = new[]
        {
            new ModelPart("encoder.int8.onnx", 652282294),
            new ModelPart("decoder.int8.onnx", 11845274),
            new ModelPart("joiner.int8.onnx", 6355277),
            new ModelPart("tokens.txt", 93939),
        },
    };

    public static readonly IReadOnlyList<WhisperModelInfo> All = new[]
    {
        Parakeet,
        new WhisperModelInfo("ggml-tiny-q5_1.bin", "Tiny (Q5)", 31, "≈ 0,4 GB RAM", "Kleiner Download für die Live-Vorschau"),
        new WhisperModelInfo("ggml-tiny.bin", "Tiny", 75, "≈ 0,4 GB RAM", "Sehr schnell, für Entwürfe"),
        new WhisperModelInfo("ggml-base-q5_1.bin", "Base (Q5)", 57, "≈ 0,4 GB RAM", "Base in klein – gute Live-Vorschau"),
        new WhisperModelInfo("ggml-base.bin", "Base", 142, "≈ 0,5 GB RAM", "Schnell, gute Grundqualität"),
        new WhisperModelInfo("ggml-small-q5_1.bin", "Small (Q5)", 181, "≈ 0,7 GB RAM", "Ausgewogen bei kleinem Download"),
        new WhisperModelInfo("ggml-small.bin", "Small", 466, "≈ 1 GB RAM", "Ausgewogen – empfohlen für ältere PCs"),
        new WhisperModelInfo("ggml-large-v3-turbo-q5_0.bin", "Large v3 Turbo (Q5)", 547, "≈ 1,5 GB RAM", "Beste Whisper-Qualität für 8-GB-PCs") { Badge = "empfohlen" },
        new WhisperModelInfo("ggml-large-v3-turbo-q8_0.bin", "Large v3 Turbo (Q8)", 834, "≈ 2 GB RAM", "Fast verlustfrei, etwas genauer als Q5"),
        new WhisperModelInfo("ggml-medium.bin", "Medium", 1462, "≈ 2,6 GB RAM", "Sehr genau, langsamer"),
        new WhisperModelInfo("ggml-large-v3-q5_0.bin", "Large v3 (Q5)", 1031, "≈ 2,4 GB RAM", "Volles Large-v3 – sehr genau bei Dialekt und Fachbegriffen"),
        new WhisperModelInfo("ggml-large-v3-turbo.bin", "Large v3 Turbo", 1549, "≈ 3 GB RAM", "Höchste Turbo-Genauigkeit, ab 16 GB RAM"),
    };

    /// <summary>Silero-VAD für whisper.cpp: erkennt Sprechabschnitte und verhindert erfundenen Text in Pausen.</summary>
    public static readonly WhisperModelInfo Vad = new("ggml-silero-v6.2.0.bin", "Silero VAD 6.2", 1, "≈ 20 MB RAM",
        "Erkennt Sprechpausen vor der Transkription")
    { BaseUrl = "https://huggingface.co/ggml-org/whisper-vad/resolve/main/" };

    public static WhisperModelInfo? Find(string? fileName) => fileName == null ? null : All.FirstOrDefault(m => m.FileName == fileName);

    public static WhisperModelInfo? FindByPath(string? path) =>
        path == null ? null : All.FirstOrDefault(m => string.Equals(Path.GetFullPath(m.LocalPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    public static bool SuitableForLive(WhisperModelInfo model) =>
        model.Engine == SpeechEngine.Parakeet || model.FileName.StartsWith("ggml-tiny", StringComparison.Ordinal) ||
        model.FileName.StartsWith("ggml-base", StringComparison.Ordinal);

    /// <summary>Wird das Modell für eine Sprache mit eigenem Sprachcode unterstützt?</summary>
    public static bool SupportsLanguage(WhisperModelInfo model, string? language) =>
        model.Engine != SpeechEngine.Parakeet || string.IsNullOrEmpty(language) || language == "auto" || ParakeetLanguages.Contains(language);

    public static readonly IReadOnlySet<string> ParakeetLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu", "it", "lv", "lt", "mt", "pl", "pt", "ro", "sk",
        "sl", "es", "sv", "ru", "uk",
    };

    public static WhisperModelInfo? ResolveInstalled(string? selected, IEnumerable<WhisperModelInfo> candidates, bool useFallback = true)
    {
        var available = candidates.Where(model => model.IsInstalled).ToArray();
        return available.FirstOrDefault(model => model.FileName == selected) ?? (useFallback ? available.FirstOrDefault() : null);
    }

    public static IEnumerable<WhisperModelInfo> Installed => All.Where(m => m.IsInstalled);

    public static async Task DownloadAsync(WhisperModelInfo model, IProgress<ModelDownload>? progress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromHours(3));
        var token = timeout.Token;
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LassMalQuatschen/2.3");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (!model.IsMultiPart)
        {
            await DownloadFileAsync(http, model.Url, model.LocalPath, null, model.SizeMb * 1024L * 1024 * 8 / 10, 0, null, watch, progress, token)
                .ConfigureAwait(false);
        }
        else
        {
            long total = model.Parts.Sum(p => p.Bytes);
            long done = 0;
            var folder = Directory.CreateDirectory(model.LocalPath).FullName;
            foreach (var part in model.Parts)
            {
                var target = Path.Combine(folder, part.Name);
                if (!(File.Exists(target) && new FileInfo(target).Length == part.Bytes))
                    await DownloadFileAsync(http, (model.BaseUrl ?? "") + part.Name, target, part.Bytes, part.Bytes, done, total, watch, progress, token)
                        .ConfigureAwait(false);
                done += part.Bytes;
            }
            progress?.Report(new ModelDownload(total, total, total / Math.Max(0.1, watch.Elapsed.TotalSeconds)));
        }
        // Der kleine Sprachpausen-Filter gehört zu jeder lokalen Transkription dazu.
        await EnsureVadAsync(token).ConfigureAwait(false);
    }

    /// <summary>Lädt Silero-VAD (≈ 0,9 MB) nach, falls er fehlt. Fehler werden ignoriert: Die Erkennung nutzt dann den Pegel.</summary>
    public static async Task<bool> EnsureVadAsync(CancellationToken ct)
    {
        if (Vad.IsInstalled) return true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LassMalQuatschen/2.3");
            await DownloadFileAsync(http, Vad.Url, Vad.LocalPath, null, 500_000, 0, null,
                System.Diagnostics.Stopwatch.StartNew(), null, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    internal static async Task DownloadFileAsync(HttpClient http, string url, string destination, long? exact, long minimum,
        long previous, long? overall, System.Diagnostics.Stopwatch watch, IProgress<ModelDownload>? progress, CancellationToken token)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        long? total = overall ?? resp.Content.Headers.ContentLength;
        long? expected = exact ?? resp.Content.Headers.ContentLength;
        var tmp = destination + ".part";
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
                    if (exact.HasValue && read > exact.Value) throw new InvalidDataException("Die Modelldatei ist größer als erwartet.");
                    double seconds = watch.Elapsed.TotalSeconds;
                    if (seconds - last >= 0.25)
                    {
                        last = seconds;
                        progress?.Report(new ModelDownload(previous + read, total, (previous + read) / Math.Max(0.1, seconds)));
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if ((expected.HasValue && read != expected.Value) || read < minimum)
                throw new InvalidDataException("Der Download ist unvollständig.");
            File.Move(tmp, destination, true);
            if (overall == null)
                progress?.Report(new ModelDownload(read, read, read / Math.Max(0.1, watch.Elapsed.TotalSeconds)));
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static void Delete(WhisperModelInfo model)
    {
        if (model.IsMultiPart)
        {
            if (Directory.Exists(model.LocalPath)) Directory.Delete(model.LocalPath, true);
        }
        else if (File.Exists(model.LocalPath)) File.Delete(model.LocalPath);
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
