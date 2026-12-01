using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public sealed class ReplacementTests
{
    [Fact]
    public void ReplacingSpeechKeepsVideoAndOtherSpeakersAtTheirOriginalTimes()
    {
        var project = new PodcastProject();
        var video = project.TrackFor("obs", "OBS", TrackKind.Video);
        var guest = project.TrackFor("mic:b", "Gast", TrackKind.Audio);
        var source = project.AddMedia(video, "clip.mp4", "Moderation",
            new MediaInfo { Duration = 5, Kind = MediaKind.Video, HasAudio = true, HasVideo = true }, 2, "Moderation");
        var other = project.AddMedia(guest, "guest.wav", "Gast", new MediaInfo { Duration = 4, HasAudio = true }, 4, "Gast");
        project.Timeline.FindMedia(source.MediaId)!.PodcastTranscript = new Transcript
        {
            Words = new() { new() { Text = "Autos", Start = 1, End = 1.5 }, new() { Text = "gegessen", Start = 2, End = 2.4 } },
        };
        var replacement = PodcastReplacement.Apply(project, source.Id, 3, 3.5, "retake.wav", "Erdbeeren", "Moderation");
        Assert.Equal(4, other.Start);
        Assert.Equal(8, project.Timeline.Duration);
        Assert.Equal(new[] { 2d, 3d, 3.5d }, video.Clips.Select(c => c.Start));
        Assert.True(video.Clips[1].MuteAudio);
        Assert.InRange(replacement.AudioFadeIn, 0.005, 0.020);
        Assert.Equal(new[] { "Erdbeeren", "gegessen" }, PodcastMedia.SpeakerLines(project.Timeline).Select(l => l.Text));
    }

    [Fact]
    public async Task PreparedTakeFitsTheSelectedRange()
    {
        if (!Ffmpeg.IsAvailable) return;
        var folder = Directory.CreateTempSubdirectory("podcast-retake-test").FullName;
        try
        {
            var raw = Path.Combine(folder, "take.wav");
            var fit = Path.Combine(folder, "fit.wav");
            await PodcastMedia.RunAsync(new[] { "-f", "lavfi", "-i", "sine=frequency=340:duration=1.1",
                "-af", "adelay=175,apad=pad_dur=0.2", raw }, default);
            await PodcastReplacement.PrepareAsync(raw, fit, 0.9, default, matchTone: true);
            Assert.InRange((await MediaProbe.ProbeAsync(fit)).Duration, 0.895, 0.905);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ExistingProjectsKeepTheirLocalFinalTranscriptSetting()
    {
        var episode = System.Text.Json.JsonSerializer.Deserialize<PodcastProject>("""{"FinalLocalTranscript":true}""")!;
        Assert.Equal("local", episode.EffectiveFinalProvider);
        episode.FinalTranscriptProvider = "cloud";
        Assert.Equal("cloud", episode.EffectiveFinalProvider);
        Assert.False(new PodcastProject().CloudEnabled);
    }
}
