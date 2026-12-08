using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;

namespace SimplexSuite.Services;

internal sealed record SpeakerInterval(int Speaker, double Start, double End);

/// <summary>Sprechererkennung für einen Clip im Schnitt („Sprecher aus einem Clip aufteilen“) – nutzt dieselben Modelle wie „Transkribieren“.</summary>
internal static class PodcastSpeakers
{
    public static bool ModelsInstalled => SpeakerDiarization.IsInstalled;

    public static Task InstallModelsAsync(CancellationToken ct) => SpeakerDiarization.DownloadAsync(null, ct);

    public static async Task<IReadOnlyList<SpeakerInterval>> DetectAsync(string input, double start, double length,
        int speakers, IProgress<double> progress, CancellationToken ct)
    {
        if (length > 4 * 3600) throw new InvalidOperationException("Teile Clips von mehr als vier Stunden vor der Sprechererkennung.");
        if (!ModelsInstalled) throw new InvalidOperationException("Installiere zuerst die lokalen Sprechermodelle in den Einstellungen.");
        var wav = AppPaths.NewTempFile(".wav");
        try
        {
            await PodcastMedia.RunAsync(new[] { "-ss", TimeFormat.Inv(start), "-i", input,
                "-t", TimeFormat.Inv(length), "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav }, ct);
            float[] samples;
            await using (var stream = File.OpenRead(wav)) samples = SpeechSession.ReadWav16k(stream);
            var turns = await SpeakerDiarization.RunAsync(samples, speakers, AppSettings.Current.WhisperThreads, progress, ct);
            double until = 0;
            var result = new List<SpeakerInterval>();
            foreach (var turn in turns.OrderBy(s => s.Start).ThenByDescending(s => s.End))
            {
                double begin = Math.Max(until, turn.Start);
                double end = Math.Min(turn.End, length);
                if (end - begin < 0.06) continue;
                result.Add(new SpeakerInterval(turn.Speaker, begin, end));
                until = end;
            }
            return result;
        }
        finally { File.Delete(wav); }
    }
}
