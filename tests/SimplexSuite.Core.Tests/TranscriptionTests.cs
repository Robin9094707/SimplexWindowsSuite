using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;
using Xunit;

namespace SimplexSuite.Core.Tests;

public class TranscriptionTests
{
    private static float[] Tone(double seconds, double amp, int rate = 16000)
    {
        var d = new float[(int)(seconds * rate)];
        for (int i = 0; i < d.Length; i++) d[i] = (float)(amp * Math.Sin(2 * Math.PI * 220 * i / rate) * (0.6 + 0.4 * Math.Sin(2 * Math.PI * 3 * i / rate)));
        return d;
    }

    [Fact]
    public void EnergyRegionsFindSpeechBetweenPauses()
    {
        var samples = Tone(1, 0.0005).Concat(Tone(2, 0.3)).Concat(Tone(3, 0.0005)).Concat(Tone(1.5, 0.3)).Concat(Tone(1, 0.0005)).ToArray();
        var regions = SpeechSession.EnergyRegions(samples, 16000);
        Assert.Equal(2, regions.Count);
        Assert.InRange(regions[0].Start, 0.7, 1.0);
        Assert.InRange(regions[0].End, 3.0, 3.7);
        Assert.InRange(regions[1].Start, 5.7, 6.0);
        Assert.InRange(regions[1].End, 7.5, 8.2);
    }

    [Fact]
    public void SilenceHasNoRegions()
    {
        Assert.Empty(SpeechSession.EnergyRegions(new float[16000 * 5], 16000));
    }

    [Fact]
    public void ChunksJoinNearbyAndSplitLongRegions()
    {
        var chunks = SpeechSession.Chunks(new[]
        {
            new SpeechRegion(0, 3), new SpeechRegion(3.4, 6), new SpeechRegion(10, 70),
        }, 25, 0.6);
        Assert.Equal(new SpeechRegion(0, 6), chunks[0]);
        Assert.Equal(4, chunks.Count);
        Assert.All(chunks, c => Assert.True(c.Length <= 25.0001));
        Assert.Equal(70, chunks[^1].End, 3);
    }

    [Fact]
    public void ParakeetTokensBecomeWords()
    {
        var words = ParakeetWords(new[] { " Hal", "lo", " Welt", ".", " Wie", " geht's", "?" },
            new[] { 0.0f, 0.2f, 0.5f, 0.8f, 1.2f, 1.5f, 1.9f });
        Assert.Equal(new[] { "Hallo", "Welt.", "Wie", "geht's?" }, words.Select(w => w.Text));
        Assert.Equal(0.5, words[1].Start, 3);
        Assert.True(words[0].End <= words[1].Start + 1e-6);
        Assert.True(words[^1].End > words[^1].Start);
    }

    private static IReadOnlyList<TranscriptWord> ParakeetWords(string[] tokens, float[] starts)
    {
        var type = typeof(SpeechSession).Assembly.GetType("SimplexSuite.Core.Transcription.ParakeetSession")!;
        var method = type.GetMethod("Words")!;
        return (IReadOnlyList<TranscriptWord>)method.Invoke(null, new object?[] { tokens, starts, null, 3.0 })!;
    }

    [Fact]
    public void ModelCatalogIsConsistent()
    {
        Assert.Equal(WhisperModels.All.Count, WhisperModels.All.Select(m => m.FileName).Distinct().Count());
        Assert.Contains(WhisperModels.All, m => m.Engine == SpeechEngine.Parakeet && WhisperModels.SuitableForLive(m));
        Assert.True(WhisperModels.SupportsLanguage(WhisperModels.Parakeet, "de"));
        Assert.False(WhisperModels.SupportsLanguage(WhisperModels.Parakeet, "ja"));
        Assert.All(WhisperModels.Parakeet.Parts, p => Assert.True(p.Bytes > 0));
    }

    /// <summary>Echter Parakeet-Lauf: SIMPLEX_PARAKEET_DIR (Modellordner) und SIMPLEX_SPEECH_WAV (deutsche Sprachprobe).</summary>
    [Fact]
    public async Task ParakeetTranscribesLongFileAcrossPauses()
    {
        var dir = Environment.GetEnvironmentVariable("SIMPLEX_PARAKEET_DIR");
        var speech = Environment.GetEnvironmentVariable("SIMPLEX_SPEECH_WAV");
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(speech) || !Ffmpeg.IsAvailable) return;
        var file = AppPaths.NewTempFile(".wav");
        // Sprache · 8 s Stille · Sprache · 4 s Stille · Sprache
        await PodcastMedia.RunAsync(new[] { "-i", speech, "-i", speech, "-i", speech, "-filter_complex",
            "[0]aresample=48000,apad=pad_dur=8[a];[1]aresample=48000,apad=pad_dur=4[b];[2]aresample=48000[c];[a][b][c]concat=n=3:v=0:a=1",
            "-ac", "1", file }, default);
        var info = await MediaProbe.ProbeAsync(file);
        var options = new TranscriptionOptions { ModelPath = dir, Language = "de", Threads = 4,
            VadModelPath = Environment.GetEnvironmentVariable("SIMPLEX_VAD_MODEL") };
        var t = await PodcastMedia.TranscribeAsync(file, info.Duration, options, null, default);
        var text = string.Join(" ", t.Words.Select(w => w.Text));
        Assert.True(t.Words.Count >= 6, text);
        Assert.True(t.Words.Zip(t.Words.Skip(1)).All(p => p.First.Start <= p.Second.Start + 1e-6), text);
        // Drei Wiederholungen: Wörter müssen in allen drei Sprechblöcken liegen, nicht in der Stille.
        double s = (info.Duration - 12) / 3;
        Assert.Contains(t.Words, w => w.Start < s);
        Assert.Contains(t.Words, w => w.Start > s + 7.7 && w.Start < 2 * s + 8);
        Assert.Contains(t.Words, w => w.Start > 2 * s + 11.7);
        Assert.DoesNotContain(t.Words, w => (w.Start > s + 0.5 && w.End < s + 7.5) || (w.Start > 2 * s + 8.5 && w.End < 2 * s + 11.5));
        File.Delete(file);
    }
}
