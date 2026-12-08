using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public sealed class StudioUpdateTests
{
    [Fact]
    public void FoldersAndRecordedTimeSurviveProjectEdits()
    {
        var root = Directory.CreateTempSubdirectory("podcast-history");
        try
        {
            var store = new PodcastProjects(root.FullName);
            var folder = Guid.NewGuid();
            var legacy = new PodcastProject { Name = "Alt" };
            var take = Guid.NewGuid();
            var mic1 = legacy.TrackFor("mic:a", "Robin", TrackKind.Audio);
            var mic2 = legacy.TrackFor("mic:b", "Gast", TrackKind.Audio);
            var info = new MediaInfo { Duration = 40, Kind = MediaKind.Audio, HasAudio = true };
            legacy.AddMedia(mic1, "one.wav", "Robin", info, 0, "Robin", take);
            legacy.AddMedia(mic2, "two.wav", "Gast", info, 0, "Gast", take);
            store.Save(legacy);

            var episode = new PodcastProject { Name = "Neu", ShowId = folder, SortIndex = 3 };
            episode.Recordings.Add(new PodcastRecording(Guid.NewGuid(), 55,
                new[] { new RecordingMicrophone("Gast", "b", "USB-Mikrofon", 54) }));
            store.Save(episode);

            Assert.Equal(folder, store.List().Single(e => e.Id == episode.Id).ShowId);
            Assert.Equal(3, store.List().Single(e => e.Id == episode.Id).SortIndex);
            Assert.Null(store.List().Single(e => e.Id == legacy.Id).ShowId);
            var stats = PodcastStatistics.From(store.List().Select(e => store.Load(e.Id)));
            Assert.Equal(2, stats.Takes);
            Assert.Equal(95, stats.Seconds);
            Assert.Equal(94, stats.Speakers.Single(s => s.Name == "Gast").Seconds);
            Assert.Equal(episode.Recordings[0].Id, store.Load(episode.Id).Recordings.Single().Id);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task WordRetakeUsesTheExactSampleCountAndOriginalBoundaries()
    {
        if (!Ffmpeg.IsAvailable) return;
        var dir = Directory.CreateTempSubdirectory("podcast-exact-retake");
        try
        {
            var source = Path.Combine(dir.FullName, "source.wav");
            var input = Path.Combine(dir.FullName, "input.wav");
            var output = Path.Combine(dir.FullName, "output.wav");
            const int rate = 48000;
            const int frames = 15137;
            var old = Enumerable.Range(0, frames).Select(i => (float)(0.2 * Math.Cos(i * 0.1))).ToArray();
            var replacement = Enumerable.Range(0, frames).Select(i => (float)(0.3 * Math.Sin(i * 0.2))).ToArray();
            using (var file = File.Create(source)) AudioIO.WriteWav16(file, old, rate, 1);
            using (var file = File.Create(input)) AudioIO.WriteWav16(file, replacement, rate, 1);
            double duration = (double)frames / rate;
            var model = Environment.GetEnvironmentVariable("PODCAST_TEST_RETAKE_MODEL");
            await PodcastReplacement.PrepareAsync(input, output, duration, default, matchTone: true,
                source, 0, duration, denoiseModel: model);
            var samples = await AudioIO.DecodeAsync(output, rate, 1);
            Assert.Equal(frames, samples.Length);
            Assert.InRange(samples[0], old[0] - 0.003, old[0] + 0.003);
            Assert.InRange(samples[^1], old[^1] - 0.004, old[^1] + 0.004);
            Assert.True(samples.Skip(700).Take(100).Max() > 0.05);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void OfflineSummaryRetainsChronologicalQuotes()
    {
        var summary = PodcastSummary.Extract(new[]
        {
            "[00:01] Moderator: Menschen besuchen heute gemeinsam die Werkstatt.",
            "[00:02] Gast: Die Werkstatt organisiert den nächsten Podcast.",
            "[02:15] Gast: Musik begleitet das Sommerfest auf dem Marktplatz.",
        }, 3);
        Assert.Contains("Werkstatt", summary);
        Assert.True(summary.IndexOf("00:01", StringComparison.Ordinal) < summary.IndexOf("02:15", StringComparison.Ordinal));
    }
}
