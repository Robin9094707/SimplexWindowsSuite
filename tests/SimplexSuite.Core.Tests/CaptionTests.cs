using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public sealed class CaptionTests
{
    [Fact]
    public async Task WordCaptionsFollowEditedTimelineAndRenderIntoVideo()
    {
        var folder = Directory.CreateTempSubdirectory("podcast-caption-test").FullName;
        try
        {
            var episode = new PodcastProject();
            var timeline = episode.Timeline;
            timeline.Width = 320;
            timeline.Height = 180;
            timeline.PodcastKaraoke = true;
            var track = episode.TrackFor("mic:a", "Moderation", TrackKind.Audio);
            string wav = Path.Combine(folder, "clip.wav");
            var clip = episode.AddMedia(track, wav, "Moderation", new MediaInfo { HasAudio = true, Duration = 2 }, 0.1);
            timeline.FindMedia(clip.MediaId)!.PodcastTranscript = new Transcript
            {
                Words = new()
                {
                    new() { Text = "{Hallo}", Start = 0.1, End = 0.5 },
                    new() { Text = "Welt", Start = 0.6, End = 1.0 },
                },
            };
            var ass = Path.Combine(folder, "captions.ass");
            Assert.True(PodcastCaptions.WriteAss(ass, timeline, 0.3, 0.85));
            string lines = File.ReadAllText(ass);
            Assert.Contains(@"0:00:00.00,0:00:00.30,Podcast,,0,0,0,,{\c&H44E1FF&}(Hallo){\r} Welt", lines);
            Assert.Contains(@"{\c&H44E1FF&}Welt{\r}", lines);
            episode.CutRange(0.19, 0.61);
            Assert.Equal("Welt", Assert.Single(PodcastMedia.SpeakerLines(timeline)).Text);

            if (!Ffmpeg.IsAvailable) return;
            await PodcastMedia.RunAsync(new[] { "-f", "lavfi", "-i", "sine=frequency=440:duration=2", wav }, default);
            var mp4 = Path.Combine(folder, "karaoke.mp4");
            await RenderGraphBuilder.ExportAsync(timeline, new ExportSettings { Container = "mp4" }, mp4, null, default);
            Assert.True((await MediaProbe.ProbeAsync(mp4)).HasVideo);
        }
        finally { Directory.Delete(folder, true); }
    }
}
