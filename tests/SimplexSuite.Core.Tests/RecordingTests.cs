using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public class RecordingTests
{
    private static float[] Voice(double seconds, double amp, double noise)
    {
        var rnd = new Random(3);
        var d = new float[(int)(seconds * 48000)];
        for (int i = 0; i < d.Length; i++)
        {
            double t = i / 48000.0;
            bool talking = (int)(t * 2) % 3 != 0;
            d[i] = (float)((talking ? amp * Math.Sin(2 * Math.PI * 180 * t) : 0) + noise * (rnd.NextDouble() * 2 - 1));
        }
        return d;
    }

    [Theory]
    [InlineData(0.25, 0.0005, LevelVerdict.Good)]
    [InlineData(0.01, 0.0005, LevelVerdict.TooQuiet)]
    [InlineData(1.2, 0.0005, LevelVerdict.Clipping)]
    [InlineData(0.0, 0.0, LevelVerdict.NoSignal)]
    public void LevelMeterJudgesGain(double amp, double noise, LevelVerdict expected)
    {
        var meter = new LevelMeter();
        var samples = Voice(6, amp, noise).Select(v => Math.Clamp(v, -1f, 1f)).ToArray();
        meter.Add(samples);
        var report = meter.Report();
        Assert.Equal(expected, report.Verdict);
        Assert.False(string.IsNullOrWhiteSpace(report.Advice));
    }

    [Fact]
    public void PcmConversionRoundTrips()
    {
        var source = new[] { 0f, 0.5f, -0.5f, 1.5f, -1f };
        var bytes = new byte[source.Length * 3];
        Assert.Equal(15, PcmConvert.FloatTo24(source, bytes));
        int Read(int i) => (bytes[i * 3] | bytes[i * 3 + 1] << 8 | (sbyte)bytes[i * 3 + 2] << 16);
        Assert.Equal(0, Read(0));
        Assert.InRange(Read(1), 4194303, 4194304);
        Assert.InRange(Read(2), -4194304, -4194303);
        Assert.Equal(8388607, Read(3));
        var pcm16 = new byte[source.Length * 2];
        PcmConvert.FloatTo16(source, pcm16);
        Assert.InRange(BitConverter.ToInt16(pcm16, 2), (short)16383, (short)16384);
        var meter = new LevelMeter();
        meter.AddPcm16(pcm16);
        Assert.InRange(meter.CurrentPeak, 0.99f, 1f);
    }

    [Fact]
    public void MarkersFollowCutsAndBecomeChapters()
    {
        var project = new PodcastProject();
        var track = project.TrackFor("mic:a", "A", TrackKind.Audio);
        project.AddMedia(track, "a.wav", "A", new MediaInfo { HasAudio = true, Kind = MediaKind.Audio, Duration = 100 }, 0);
        project.Timeline.AddMarker(10, "Begrüßung");
        project.Timeline.AddMarker(40, "Thema");
        project.Timeline.AddMarker(25);
        Assert.Equal(new[] { 10.0, 25, 40 }, project.Timeline.Markers.Select(m => m.Time));
        project.CutRange(20, 30);
        Assert.Equal(new[] { 10.0, 20, 30 }, project.Timeline.Markers.Select(m => m.Time));
        var chapters = project.Timeline.ChaptersFor(0, project.Timeline.Duration);
        Assert.Equal("Intro", chapters[0].Title);
        Assert.Equal(0, chapters[0].Time);
        Assert.Equal(4, chapters.Count);
        var round = VideoProject.FromJson(project.Timeline.ToJson());
        Assert.Equal(3, round.Markers.Count);
    }

    [Fact]
    public async Task ExportWritesChapters()
    {
        if (!Ffmpeg.IsAvailable) return;
        var wav = AppPaths.NewTempFile(".wav");
        await AudioIO.EncodeAsync(Voice(6, 0.2, 0.001), 48000, 1, wav, new AudioExportOptions { Format = "wav16" });
        var project = new PodcastProject();
        var info = await MediaProbe.ProbeAsync(wav);
        project.AddMedia(project.TrackFor("mic:a", "A", TrackKind.Audio), wav, "A", info, 0);
        project.Timeline.AddMarker(0, "Start");
        project.Timeline.AddMarker(3, "Mitte");
        foreach (var container in new[] { "mp3", "m4a" })
        {
            var output = AppPaths.NewTempFile("." + container);
            var settings = new ExportSettings { Container = container, VideoCodec = "", AudioBitrateKbps = 128,
                Chapters = project.Timeline.ChaptersFor(0, project.Timeline.Duration) };
            await RenderGraphBuilder.ExportAsync(project.Timeline, settings, output, null, default);
            var probe = await Ffmpeg.RunToolAsync(Ffmpeg.FfprobePath, new[] { "-v", "error", "-show_chapters", "-of", "json", output }, default);
            Assert.Contains("Mitte", probe.StdOut);
            Assert.Contains("Start", probe.StdOut);
            File.Delete(output);
        }
        File.Delete(wav);
    }
}
