using System.Diagnostics;
using System.Numerics;

namespace SimplexSuite.Core.Transcription;

/// <summary>Messwerte des PCs für die Modellwahl.</summary>
public sealed record HardwareInfo(int Cores, double RamGb, double Gflops, string? CpuName = null)
{
    /// <summary>Leistungsklasse 0 (schwach) bis 3 (sehr stark).</summary>
    public int Tier => RamGb < 5.5 || Gflops < 12 ? 0 : RamGb < 11 || Gflops < 40 ? 1 : RamGb < 24 || Gflops < 110 ? 2 : 3;

    public string TierName => Tier switch { 0 => "Einsteiger-PC", 1 => "Solider Alltags-PC", 2 => "Schneller PC", _ => "Sehr starker PC" };
}

/// <summary>Empfohlene Einstellungen für Aufnahme und Transkription.</summary>
public sealed record ModelRecommendation(WhisperModelInfo Final, WhisperModelInfo Live, int Threads, bool SpeakerDetection,
    double FinalSpeed, string Summary, IReadOnlyList<string> Reasons);

/// <summary>Misst kurz die Rechenleistung und schlägt passende lokale Sprachmodelle vor.</summary>
public static class HardwareAdvisor
{
    /// <summary>Arbeitsspeicher, Kerne und eine kurze Rechenmessung (Matrixmultiplikation auf allen Kernen, ≈ 1 s).</summary>
    public static HardwareInfo Measure(TimeSpan? budget = null, string? cpuName = null)
    {
        double ram = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024d / 1024 / 1024;
        return new HardwareInfo(Environment.ProcessorCount, Math.Round(ram, 1), Math.Round(Benchmark(budget ?? TimeSpan.FromSeconds(1)), 1), cpuName);
    }

    /// <summary>Gleitkomma-Leistung in GFLOPS über alle Kerne (SIMD-Matrixprodukt, wie es Sprachmodelle nutzen).</summary>
    public static double Benchmark(TimeSpan budget)
    {
        const int n = 192;
        int workers = Math.Max(1, Environment.ProcessorCount);
        var a = new float[n * n];
        var b = new float[n * n];
        var random = new Random(7);
        for (int i = 0; i < a.Length; i++) { a[i] = (float)random.NextDouble(); b[i] = (float)random.NextDouble(); }
        // Transponiert, damit beide Operanden zeilenweise im Speicher liegen.
        var bt = new float[n * n];
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) bt[j * n + i] = b[i * n + j];

        Multiply(a, bt, new float[n * n], n); // Aufwärmen (JIT)
        long operations = 0;
        var watch = Stopwatch.StartNew();
        var deadline = budget.TotalSeconds;
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ =>
        {
            var c = new float[n * n];
            long local = 0;
            while (watch.Elapsed.TotalSeconds < deadline)
            {
                Multiply(a, bt, c, n);
                local += 2L * n * n * n;
            }
            Interlocked.Add(ref operations, local);
        });
        return operations / Math.Max(0.05, watch.Elapsed.TotalSeconds) / 1e9;
    }

    private static void Multiply(float[] a, float[] bt, float[] c, int n)
    {
        int width = Vector<float>.Count;
        for (int i = 0; i < n; i++)
        {
            var row = a.AsSpan(i * n, n);
            for (int j = 0; j < n; j++)
            {
                var col = bt.AsSpan(j * n, n);
                var sum = Vector<float>.Zero;
                int k = 0;
                for (; k <= n - width; k += width) sum += new Vector<float>(row[k..]) * new Vector<float>(col[k..]);
                float total = Vector.Dot(sum, Vector<float>.One);
                for (; k < n; k++) total += row[k] * col[k];
                c[i * n + j] = total;
            }
        }
    }

    private static WhisperModelInfo Model(string file) => WhisperModels.Find(file) ?? throw new InvalidOperationException(file);

    /// <summary>Empfiehlt Modelle für Endfassung und Live-Mitschrift passend zu Sprache, Arbeitsspeicher und Rechenleistung.</summary>
    public static ModelRecommendation Recommend(HardwareInfo hw, string? language)
    {
        bool parakeet = WhisperModels.SupportsLanguage(WhisperModels.Parakeet, language) && language is not (null or "" or "auto");
        int tier = hw.Tier;
        var reasons = new List<string>
        {
            $"{hw.Cores} Prozessorkerne, {hw.RamGb:0.#} GB Arbeitsspeicher, Rechenleistung ≈ {hw.Gflops:0} GFLOPS → {hw.TierName}.",
        };

        WhisperModelInfo final = tier switch
        {
            0 => parakeet && hw.RamGb >= 3.5 ? WhisperModels.Parakeet : Model("ggml-small-q5_1.bin"),
            1 => parakeet ? WhisperModels.Parakeet : Model("ggml-large-v3-turbo-q5_0.bin"),
            2 => parakeet ? WhisperModels.Parakeet : Model("ggml-large-v3-turbo-q5_0.bin"),
            _ => parakeet ? WhisperModels.Parakeet : Model("ggml-large-v3-turbo-q8_0.bin"),
        };
        reasons.Add(final.Engine == SpeechEngine.Parakeet
            ? "Endfassung: Parakeet v3 – sehr genau mit Satzzeichen, auf dem Prozessor besonders schnell."
            : $"Endfassung: {final.DisplayName} – {final.Description}.");

        // Live-Mitschrift während der Aufnahme: klein und flink, damit die Aufnahme nie ins Stocken kommt.
        WhisperModelInfo live = tier == 0 ? Model("ggml-tiny-q5_1.bin") : Model("ggml-base-q5_1.bin");
        reasons.Add(tier == 0
            ? "Live-Text: Tiny – schont den Prozessor, damit die Aufnahme sicher läuft."
            : "Live-Text: Base – zeigt das Gesprochene flüssig wie einen mitlaufenden Liedtext.");

        int threads = Math.Clamp(hw.Cores - (hw.Cores > 4 ? 2 : 1), 1, 8);
        bool speakers = hw.RamGb >= 3.5;
        if (speakers) reasons.Add("Sprechererkennung (≈ 30 MB) läuft auf diesem PC gut.");

        double speed = EstimateSpeed(final, hw);
        string summary = $"{hw.TierName}: {final.DisplayName} für die Endfassung, {live.DisplayName} für den Live-Text. " +
                         $"Eine Stunde Podcast dauert etwa {Duration(3600 / speed)}.";
        return new ModelRecommendation(final, live, threads, speakers, speed, summary, reasons);
    }

    /// <summary>Grobe Schätzung „×-mal schneller als Echtzeit“.</summary>
    public static double EstimateSpeed(WhisperModelInfo model, HardwareInfo hw)
    {
        double weight = model.Engine == SpeechEngine.Parakeet ? 0.35
            : model.FileName.Contains("tiny") ? 0.25
            : model.FileName.Contains("base") ? 0.45
            : model.FileName.Contains("small") ? 1.2
            : model.FileName.Contains("turbo") ? 2.2
            : model.FileName.Contains("medium") ? 3.5 : 5.5;
        return Math.Clamp(hw.Gflops / 6 / weight, 0.3, 80);
    }

    public static string Duration(double seconds)
    {
        if (seconds < 90) return $"{Math.Max(1, Math.Round(seconds)):0} Sekunden";
        if (seconds < 5400) return $"{Math.Round(seconds / 60):0} Minuten";
        return $"{seconds / 3600:0.#} Stunden";
    }
}
