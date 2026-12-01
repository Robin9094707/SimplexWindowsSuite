using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public sealed class PodcastTests
{
    [Fact]
    public void EpisodeSavesContinuesAndCutsAllTracks()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PodcastProjects(root);
            var project = new PodcastProject { Name = "Neue Folge", Host = "Maurice" };
            var voice = project.TrackFor("mic:a", "Maurice", TrackKind.Audio);
            var media = new MediaInfo { Duration = 10, Kind = MediaKind.Audio, HasAudio = true };
            var first = project.AddMedia(voice, store.NewMedia(project.Id, ".wav"), "Sprachaufnahme", media, 0, "Maurice", voice: true);
            first.UseIsolation = false;
            project.Timeline.FindMedia(first.MediaId)!.PodcastTranscript = new Transcript { Words =
                new() { new() { Start = 7, End = 7.4, Text = "Hallo" } } };
            project.AddMedia(project.TrackFor("cam:1", "Kamera", TrackKind.Video),
                store.NewMedia(project.Id, ".mkv"), "Kamera", new MediaInfo { Duration = 10, Kind = MediaKind.Video, HasVideo = true }, 0);
            store.Save(project);
            var loaded = store.Load(project.Id);
            var nextVoice = loaded.TrackFor("mic:a", "Maurice", TrackKind.Audio);
            Assert.False(nextVoice.Clips[0].UseIsolation);
            loaded.AddMedia(nextVoice, store.NewMedia(project.Id, ".wav"), "Zweiter Take", media, loaded.Timeline.Duration, "Maurice");
            loaded.CutRange(2, 6);
            Assert.Equal(16, loaded.Timeline.Duration, 6);
            Assert.Equal(new[] { 0.0, 2.0, 6.0 }, nextVoice.Clips.Select(c => c.Start));
            Assert.Equal(6, nextVoice.Clips[1].In);
            Assert.True(nextVoice.Clips[1].AudioFadeIn > 0);
            var line = Assert.Single(PodcastMedia.SpeakerLines(loaded.Timeline));
            Assert.Equal(3, line.Start);
            Assert.Equal("Maurice", line.Speaker);
            store.Save(loaded);
            Assert.Equal("Neue Folge", Assert.Single(store.List()).Name);
            store.Delete(loaded.Id);
            Assert.Empty(store.List());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ObsImportAndExportPreserveEachAudioStreamAndTiming()
    {
        if (!Ffmpeg.IsAvailable) return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "obs.mkv");
            var exported = Path.Combine(root, "export.wav");
            await PodcastMedia.RunAsync(new[]
            {
                "-f", "lavfi", "-i", "testsrc2=s=160x90:r=24:d=2",
                "-f", "lavfi", "-i", "sine=f=440:r=48000:d=2",
                "-f", "lavfi", "-i", "sine=f=660:r=48000:d=2",
                "-map", "0:v", "-map", "1:a", "-map", "2:a", "-metadata:s:a:1", "title=Gast",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "pcm_s16le", file,
            }, default);
            var store = new PodcastProjects(root);
            var project = new PodcastProject();
            var imported = await PodcastMedia.ImportAsync(store, project.Id, file, 1, includeVideo: true, default);
            Assert.Equal(3, imported.Tracks.Count);
            Assert.Equal("Gast", imported.Media.Last(m => m.HasAudio).Speaker);
            Assert.All(imported.Tracks.SelectMany(t => t.Clips), c => Assert.Equal(1, c.Start));
            var audioTracks = imported.Tracks.Where(t => t.Kind == TrackKind.Audio).ToArray();
            Assert.Equal(2, audioTracks.Length);
            var settings = new ExportSettings { Container = "wav" };
            await RenderGraphBuilder.ExportAsync(imported, settings, exported, null, default);
            var samples = await AudioIO.DecodeAsync(exported, 48000, 1);
            Assert.InRange(samples.Length, 143000, 145000);
            Assert.All(samples.Take(40000), sample => Assert.InRange(sample, -0.00001f, 0.00001f));
            Assert.True(samples.Skip(52000).Take(12000).Max() > 0.1);
            var mp3 = Path.Combine(root, "spotify.mp3");
            await RenderGraphBuilder.ExportAsync(imported, new ExportSettings
                { Container = "mp3", PodcastLoudness = true, AudioBitrateKbps = 320, Title = "Neue Folge" }, mp3, null, default);
            var probe = await MediaProbe.ProbeAsync(mp3);
            Assert.Equal("mp3", probe.AudioCodec);
            Assert.Equal(48000, probe.SampleRate);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DenseCutsExportThroughBatches()
    {
        if (!Ffmpeg.IsAvailable) return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "sine.wav");
            await PodcastMedia.RunAsync(new[] { "-f", "lavfi", "-i", "sine=f=430:r=48000:d=1", path }, default);
            var project = new PodcastProject();
            var track = project.TrackFor("mic:a", "Maurice", TrackKind.Audio);
            var source = new MediaInfo { Duration = 0.08, HasAudio = true, Kind = MediaKind.Audio };
            for (int i = 0; i < 53; i++)
                project.AddMedia(track, path, "Ausschnitt", source, i * 0.1);
            var wave = Path.Combine(root, "dicht.wav");
            await RenderGraphBuilder.ExportAsync(project.Timeline, new ExportSettings { Container = "wav" }, wave, null, default);
            var samples = await AudioIO.DecodeAsync(wave, 48000, 1);
            Assert.InRange(samples.Length, 253000, 254000);
            Assert.True(samples.Skip(251000).Take(1000).Max() > 0.03);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task MicrophoneBleedReductionPreservesOriginalAndQuietsSecondaryTrack()
    {
        if (!Ffmpeg.IsAvailable) return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new PodcastProjects(root);
        var project = new PodcastProject();
        try
        {
            var sources = new List<IsolationInput>();
            foreach (var volume in new[] { "1", "0.12" })
            {
                var file = store.NewMedia(project.Id, ".wav");
                await PodcastMedia.RunAsync(new[] { "-f", "lavfi", "-i", $"sine=f=440:r=48000:d=1,volume={volume}", file }, default);
                var media = new MediaItem { Path = file, Duration = 1, HasAudio = true, Kind = MediaKind.Audio };
                sources.Add(new IsolationInput(media, 0));
            }
            await MicrophoneIsolation.ProcessAsync(store, project.Id, sources);
            var louder = await AudioIO.DecodeAsync(sources[0].Media.IsolatedPath!, 48000, 1);
            var lower = await AudioIO.DecodeAsync(sources[1].Media.IsolatedPath!, 48000, 1);
            var original = await AudioIO.DecodeAsync(sources[1].Media.Path, 48000, 1);
            Assert.Equal(original.Length, lower.Length);
            Assert.InRange(louder.Skip(12000).Max(), 0.12, 0.13);
            Assert.True(lower.Skip(12000).Max() < original.Skip(12000).Max() * 0.3);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
