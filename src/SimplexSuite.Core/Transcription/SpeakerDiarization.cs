using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;

namespace SimplexSuite.Core.Transcription;

/// <summary>Ein Abschnitt, in dem ein (anonymer) Sprecher redet.</summary>
public readonly record struct SpeakerTurn(double Start, double End, int Speaker);

/// <summary>
/// Lokale Sprechererkennung („Wer spricht wann?“) mit sherpa-onnx:
/// pyannote-Segmentierung 3.0 erkennt Sprecherwechsel, ein CAM++-Stimmabdruck ordnet die Abschnitte Personen zu.
/// Beide Modelle zusammen sind etwa 30 MB groß und laufen auf der CPU.
/// </summary>
public static class SpeakerDiarization
{
    public sealed record ModelFile(string Url, string Name, long Bytes);

    public static readonly ModelFile Segmentation = new(
        "https://huggingface.co/csukuangfj/sherpa-onnx-pyannote-segmentation-3-0/resolve/main/model.int8.onnx",
        "segmentation-pyannote-3.0.int8.onnx", 1540506);

    public static readonly ModelFile Embedding = new(
        "https://huggingface.co/csukuangfj/speaker-embedding-models/resolve/main/wespeaker_en_voxceleb_CAM++.onnx",
        "embedding-wespeaker-voxceleb-campplus.onnx", 29281675);

    public static IReadOnlyList<ModelFile> Files => new[] { Segmentation, Embedding };
    public static string Folder => Path.Combine(AppPaths.ModelsDir, "sprechererkennung");
    public static string PathOf(ModelFile file) => Path.Combine(Folder, file.Name);
    public static long DownloadBytes => Files.Sum(f => f.Bytes);

    public static bool IsInstalled => Files.All(f => File.Exists(PathOf(f)) && new FileInfo(PathOf(f)).Length == f.Bytes);

    public static async Task DownloadAsync(IProgress<ModelDownload>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LassMalQuatschen/2.7");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        long total = DownloadBytes, done = 0;
        foreach (var file in Files)
        {
            var target = PathOf(file);
            if (!(File.Exists(target) && new FileInfo(target).Length == file.Bytes))
                await WhisperModels.DownloadFileAsync(http, file.Url, target, file.Bytes, file.Bytes, done, total, watch, progress, ct).ConfigureAwait(false);
            done += file.Bytes;
        }
        progress?.Report(new ModelDownload(total, total, total / Math.Max(0.1, watch.Elapsed.TotalSeconds)));
    }

    public static void Delete()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
    }

    /// <summary>
    /// Ermittelt Sprecherabschnitte in 16-kHz-Mono-Audio. <paramref name="speakers"/> = feste Anzahl, sonst automatisch.
    /// </summary>
    public static Task<IReadOnlyList<SpeakerTurn>> RunAsync(float[] mono16k, int? speakers, int threads, IProgress<double>? progress, CancellationToken ct)
    {
        if (!IsInstalled) throw new InvalidOperationException("Die Modelle für die Sprechererkennung fehlen.");
        return Task.Run<IReadOnlyList<SpeakerTurn>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var config = new SherpaOnnx.OfflineSpeakerDiarizationConfig();
            config.Segmentation.Pyannote.Model = PathOf(Segmentation);
            config.Segmentation.NumThreads = Math.Clamp(threads, 1, 8);
            config.Embedding.Model = PathOf(Embedding);
            config.Embedding.NumThreads = Math.Clamp(threads, 1, 8);
            if (speakers is > 0) config.Clustering.NumClusters = speakers.Value;
            else config.Clustering.Threshold = 0.55f;
            config.MinDurationOn = 0.3f;
            config.MinDurationOff = 0.5f;
            using var diarization = new SherpaOnnx.OfflineSpeakerDiarization(config);
            SherpaOnnx.OfflineSpeakerDiarizationProgressCallback callback = (processed, total, _) =>
            {
                if (total > 0) progress?.Report(Math.Clamp(processed / (double)total, 0, 1));
                return ct.IsCancellationRequested ? 1 : 0;
            };
            var segments = diarization.ProcessWithCallback(mono16k, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            ct.ThrowIfCancellationRequested();
            return Normalize(segments.Select(s => new SpeakerTurn(s.Start, s.End, s.Speaker)));
        }, ct);
    }

    /// <summary>Sortiert und nummeriert Sprecher in der Reihenfolge ihres ersten Auftritts (0, 1, 2 …).</summary>
    public static IReadOnlyList<SpeakerTurn> Normalize(IEnumerable<SpeakerTurn> turns)
    {
        var ordered = turns.Where(t => t.End > t.Start).OrderBy(t => t.Start).ToArray();
        var map = new Dictionary<int, int>();
        foreach (var turn in ordered)
            if (!map.ContainsKey(turn.Speaker)) map[turn.Speaker] = map.Count;
        return ordered.Select(t => t with { Speaker = map[t.Speaker] }).ToArray();
    }

    /// <summary>
    /// Ordnet jedem Wort den Sprecher mit der größten zeitlichen Überschneidung zu; Wörter in Lücken bekommen den nächstgelegenen.
    /// Danach werden einzelne „Ausreißer“-Wörter innerhalb eines Satzes geglättet.
    /// </summary>
    public static void AssignSpeakers(IList<TranscriptWord> words, IReadOnlyList<SpeakerTurn> turns)
    {
        if (turns.Count == 0) return;
        int first = 0;
        foreach (var word in words)
        {
            while (first < turns.Count && turns[first].End < word.Start - 30) first++;
            double best = 0;
            int? speaker = null;
            double nearest = double.MaxValue;
            int? nearestSpeaker = null;
            for (int i = first; i < turns.Count && turns[i].Start <= word.End + 30; i++)
            {
                var t = turns[i];
                double overlap = Math.Min(word.End, t.End) - Math.Max(word.Start, t.Start);
                if (overlap > best) { best = overlap; speaker = t.Speaker; }
                double distance = word.End < t.Start ? t.Start - word.End : word.Start > t.End ? word.Start - t.End : 0;
                if (distance < nearest) { nearest = distance; nearestSpeaker = t.Speaker; }
            }
            word.Speaker = speaker ?? nearestSpeaker ?? word.Speaker;
        }
        // Einzelne abweichende Wörter zwischen zwei gleichen Nachbarn sind fast immer Messfehler an der Grenze.
        for (int i = 1; i + 1 < words.Count; i++)
            if (words[i - 1].Speaker == words[i + 1].Speaker && words[i].Speaker != words[i - 1].Speaker &&
                words[i + 1].Start - words[i - 1].End < 1.2)
                words[i].Speaker = words[i - 1].Speaker;
    }

    public static string DefaultName(int? speaker) => speaker is int s ? $"Sprecher {s + 1}" : "Sprecher";
}
