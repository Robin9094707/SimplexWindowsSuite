using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SherpaOnnx;
using NAudio.Wave;

namespace SimplexSuite.Services;

internal sealed record SpeakerInterval(int Speaker, double Start, double End);

internal static class PodcastSpeakers
{
    private static readonly (string Name, string Url, long Size) Segmentation = (
        "pyannote-segmentation-3.0.onnx",
        "https://huggingface.co/csukuangfj/sherpa-onnx-pyannote-segmentation-3-0/resolve/main/model.onnx", 5992913);
    private static readonly (string Name, string Url, long Size) Embedding = (
        "eres2net-base.onnx",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_eres2net_base_sv_zh-cn_3dspeaker_16k.onnx", 39593762);

    public static bool ModelsInstalled => new[] { Segmentation, Embedding }.All(Installed);

    private static string ModelPath(string name) => Path.Combine(AppPaths.ModelsDir, name);

    private static bool Installed((string Name, string Url, long Size) model)
    {
        var path = ModelPath(model.Name);
        return File.Exists(path) && new FileInfo(path).Length == model.Size;
    }

    public static async Task InstallModelsAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LassMalQuatschen");
        foreach (var model in new[] { Segmentation, Embedding })
        {
            if (Installed(model)) continue;
            string path = ModelPath(model.Name), temp = path + ".tmp";
            try
            {
                using var response = await http.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using (var stream = File.Create(temp)) await response.Content.CopyToAsync(stream, ct);
                if (new FileInfo(temp).Length != model.Size) throw new InvalidDataException("Das Sprecher-Modell wurde unvollständig geladen.");
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
    }

    public static async Task<IReadOnlyList<SpeakerInterval>> DetectAsync(string input, double start, double length,
        int speakers, IProgress<double> progress, CancellationToken ct)
    {
        if (length > 3600) throw new InvalidOperationException("Teile Clips von mehr als einer Stunde vor der Sprechererkennung.");
        if (!ModelsInstalled) throw new InvalidOperationException("Installiere zuerst die lokalen Sprechermodelle in den Einstellungen.");
        var wav = AppPaths.NewTempFile(".wav");
        try
        {
            await PodcastMedia.RunAsync(new[] { "-ss", TimeFormat.Inv(start), "-i", input,
                "-t", TimeFormat.Inv(length), "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav }, ct);
            ct.ThrowIfCancellationRequested();
            return await Task.Run(() =>
            {
                var config = new OfflineSpeakerDiarizationConfig();
                config.Segmentation.Pyannote.Model = ModelPath(Segmentation.Name);
                config.Embedding.Model = ModelPath(Embedding.Name);
                config.Clustering.NumClusters = speakers;
                using var diarizer = new OfflineSpeakerDiarization(config);
                using var wave = new WaveFileReader(wav);
                var samples = new float[checked((int)(wave.Length / wave.WaveFormat.BlockAlign))];
                var reader = wave.ToSampleProvider();
                int offset = 0;
                while (offset < samples.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = reader.Read(samples, offset, samples.Length - offset);
                    if (read == 0) break;
                    offset += read;
                }
                var segments = diarizer.ProcessWithCallback(samples, (done, total, _) =>
                {
                    if (ct.IsCancellationRequested) return 1;
                    if (total > 0) progress.Report((double)done / total);
                    return 0;
                }, IntPtr.Zero);
                ct.ThrowIfCancellationRequested();
                double until = 0;
                var result = new List<SpeakerInterval>();
                foreach (var segment in segments.OrderBy(s => s.Start).ThenByDescending(s => s.End))
                {
                    double begin = Math.Max(until, segment.Start);
                    double end = Math.Min(segment.End, length);
                    if (end - begin < 0.06) continue;
                    result.Add(new SpeakerInterval(segment.Speaker, begin, end));
                    until = end;
                }
                return result;
            }, ct);
        }
        finally { File.Delete(wav); }
    }
}
