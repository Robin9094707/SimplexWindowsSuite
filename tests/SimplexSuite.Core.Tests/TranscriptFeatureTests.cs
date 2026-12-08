using System.IO.Compression;
using System.Xml.Linq;
using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Transcription;
using Xunit;

namespace SimplexSuite.Core.Tests;

public class TranscriptExportTests
{
    private static Transcript Sample()
    {
        var t = new Transcript();
        void Add(double start, string text, int speaker) => t.Words.Add(new TranscriptWord { Start = start, End = start + 0.4, Text = text, Speaker = speaker });
        Add(0.0, "Hallo", 0); Add(0.5, "und", 0); Add(1.0, "willkommen.", 0);
        Add(2.0, "Danke,", 1); Add(2.5, "schön", 1); Add(3.0, "hier", 1); Add(3.5, "zu", 1); Add(4.0, "sein!", 1);
        Add(5.0, "Wie", 0); Add(5.5, "geht's?", 0);
        return t;
    }

    private static IReadOnlyList<TranscriptEntry> Entries() =>
        TranscriptExport.FromTranscript(Sample(), s => s == 0 ? "Anna" : "Ben");

    [Fact]
    public void SentencesFollowSpeakers()
    {
        var entries = Entries();
        Assert.Equal(new[] { "Anna", "Ben", "Anna" }, entries.Select(e => e.Speaker));
        Assert.Equal("Hallo und willkommen.", entries[0].Text);
    }

    [Fact]
    public void RawTextHasNoNamesOrTimes()
    {
        var text = TranscriptExport.ToText(Entries(), TranscriptExportOptions.Raw());
        Assert.DoesNotContain("Anna", text);
        Assert.DoesNotContain("[", text);
        Assert.Contains("Hallo und willkommen.", text);
        Assert.Contains("Danke, schön hier zu sein!", text);
    }

    [Fact]
    public void ProtocolHasSpeakerAndTime()
    {
        var text = TranscriptExport.ToText(Entries(), new TranscriptExportOptions { Title = "Folge 1", HeaderLines = { "Länge 0:06" } });
        Assert.StartsWith("Folge 1", text);
        Assert.Contains("[00:02] Ben: Danke, schön hier zu sein!", text);
        Assert.Contains("[00:05] Anna: Wie geht's?", text);
    }

    [Fact]
    public void LinesLayoutUsesHoursForLongEpisodes()
    {
        var entries = new[] { new TranscriptEntry(3725, 3727, "Anna", "Spät.") };
        var text = TranscriptExport.ToText(entries, new TranscriptExportOptions { Layout = TranscriptLayout.Lines, Header = false });
        Assert.Equal("[1:02:05] Anna: Spät." + Environment.NewLine, text);
    }

    [Fact]
    public void SubtitlesAreNumberedAndTimed()
    {
        var srt = TranscriptExport.ToSrt(Entries(), new TranscriptExportOptions { CaptionWords = 3 });
        Assert.StartsWith("1\n00:00:00,000 --> ", srt);
        Assert.Contains("Danke, schön hier", srt);
        var vtt = TranscriptExport.ToVtt(Entries(), new TranscriptExportOptions());
        Assert.StartsWith("WEBVTT", vtt);
        Assert.Contains("<v Ben>Danke, schön hier zu sein!", vtt);
        var lrc = TranscriptExport.ToLrc(Entries(), new TranscriptExportOptions { Title = "Test" });
        Assert.Contains("[00:02.00]Danke, schön hier zu sein!", lrc);
        var json = TranscriptExport.ToPodcastJson(Entries(), new TranscriptExportOptions());
        Assert.Contains("\"speaker\": \"Ben\"", json);
    }

    [Fact]
    public void WordDocumentIsValidOpenXml()
    {
        using var stream = new MemoryStream();
        TranscriptExport.WriteDocx(stream, Entries(), new TranscriptExportOptions { Title = "Folge <1> & mehr" });
        stream.Position = 0;
        using var zip = new ZipArchive(stream);
        foreach (var name in new[] { "[Content_Types].xml", "_rels/.rels", "word/document.xml", "word/styles.xml", "docProps/core.xml" })
        {
            var entry = zip.GetEntry(name);
            Assert.NotNull(entry);
            using var reader = new StreamReader(entry!.Open());
            XDocument.Parse(reader.ReadToEnd());
        }
        using var doc = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        var xml = doc.ReadToEnd();
        Assert.Contains("Folge &lt;1&gt; &amp; mehr", xml);
        Assert.Contains("Ben: ", xml);
    }

    [Fact]
    public void WrapSplitsLongCaptionsInTwoLines()
    {
        var wrapped = TranscriptExport.Wrap("Das ist ein ziemlich langer Untertitel mit sehr vielen Wörtern darin");
        Assert.Single(wrapped, c => c == '\n');
    }

    [Fact]
    public void LibraryRoundTripKeepsSpeakers()
    {
        var root = Path.Combine(Path.GetTempPath(), "lmq-lib-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new TranscriptLibrary(root);
            var doc = new TranscriptDocument { Title = "Alte Folge", Transcript = Sample(), SpeakersDetected = true, SpeakerNames = { [1] = "Ben" } };
            library.Save(doc);
            var loaded = library.Load(doc.Id);
            Assert.Equal("Ben", loaded.SpeakerName(1));
            Assert.Equal("Sprecher 1", loaded.SpeakerName(0));
            Assert.Equal(2, library.List().Single().Speakers);
            library.Delete(doc.Id);
            Assert.Empty(library.List());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}

public class SpeakerAndHardwareTests
{
    [Fact]
    public void WordsTakeSpeakerWithMostOverlap()
    {
        var words = new List<TranscriptWord>
        {
            new() { Start = 0, End = 0.5, Text = "a" }, new() { Start = 0.6, End = 1.0, Text = "b" },
            new() { Start = 1.1, End = 1.4, Text = "c" }, new() { Start = 1.5, End = 2.0, Text = "d" },
            new() { Start = 5.0, End = 5.5, Text = "e" }, new() { Start = 9.0, End = 9.4, Text = "f" },
        };
        var turns = SpeakerDiarization.Normalize(new[]
        {
            new SpeakerTurn(4.8, 6, 7), new SpeakerTurn(0, 1.05, 3), new SpeakerTurn(1.05, 1.2, 7), new SpeakerTurn(1.2, 2.2, 3),
        });
        Assert.Equal(0, turns[0].Speaker);
        SpeakerDiarization.AssignSpeakers(words, turns);
        Assert.Equal(new int?[] { 0, 0, 0, 0, 1, 1 }, words.Select(w => w.Speaker));
    }

    [Fact]
    public void RecommendationsFollowHardware()
    {
        var weak = HardwareAdvisor.Recommend(new HardwareInfo(2, 4, 8), "en");
        Assert.Contains("tiny", weak.Live.FileName);
        var normal = HardwareAdvisor.Recommend(new HardwareInfo(8, 16, 80), "de");
        Assert.Equal(WhisperModels.Parakeet, normal.Final);
        Assert.Contains("base", normal.Live.FileName);
        var japanese = HardwareAdvisor.Recommend(new HardwareInfo(16, 32, 200), "ja");
        Assert.Equal(SpeechEngine.Whisper, japanese.Final.Engine);
        Assert.True(normal.FinalSpeed > weak.FinalSpeed);
        Assert.InRange(normal.Threads, 1, 8);
    }

    [Fact]
    public void BenchmarkMeasuresSomething()
    {
        var gflops = HardwareAdvisor.Benchmark(TimeSpan.FromMilliseconds(200));
        Assert.True(gflops > 0.1);
    }
}

public class SubtitleEmbedTests
{
    [Theory]
    [InlineData("m4a", ".m4a", "mov_text")]
    [InlineData("mp4", ".mp4", "mov_text")]
    [InlineData("mkv", ".mkv", "subrip")]
    public async Task ExportEmbedsSubtitleTrack(string container, string extension, string codec)
    {
        if (!SimplexSuite.Core.Media.Ffmpeg.IsAvailable) return;
        var dir = SimplexSuite.Core.Common.AppPaths.NewTempDir();
        var wav = Path.Combine(dir, "voice.wav");
        var tone = new float[48000 * 3];
        for (int i = 0; i < tone.Length; i++) tone[i] = (float)(0.2 * Math.Sin(2 * Math.PI * 220 * i / 48000));
        await AudioIO.EncodeAsync(tone, 48000, 1, wav, new AudioExportOptions { Format = "wav16" });
        var info = await SimplexSuite.Core.Media.MediaProbe.ProbeAsync(wav);
        var project = SimplexSuite.Core.Video.VideoProject.CreateDefault();
        project.Tracks.Clear();
        project.Width = 320; project.Height = 180;
        var media = new SimplexSuite.Core.Video.MediaItem { Path = wav, Name = "voice.wav", Kind = info.Kind, Duration = info.Duration, HasAudio = true };
        project.Media.Add(media);
        var track = new SimplexSuite.Core.Video.Track { Name = "Anna", Kind = SimplexSuite.Core.Video.TrackKind.Audio };
        track.Clips.Add(new SimplexSuite.Core.Video.Clip { MediaId = media.Id, Start = 0, Duration = 3 });
        project.Tracks.Add(track);
        if (container != "m4a")
        {
            project.Tracks.Insert(0, new SimplexSuite.Core.Video.Track { Name = "Bild", Kind = SimplexSuite.Core.Video.TrackKind.Text });
            project.Tracks[0].Clips.Add(new SimplexSuite.Core.Video.Clip { Start = 0, Duration = 3, Text = "Folge" });
        }
        var srt = Path.Combine(dir, "t.srt");
        File.WriteAllText(srt, TranscriptExport.ToSrt(new[] { new TranscriptEntry(0.2, 1.5, "Anna", "Hallo Welt") }, new TranscriptExportOptions()));
        var output = Path.Combine(dir, "out" + extension);
        await SimplexSuite.Core.Video.RenderGraphBuilder.ExportAsync(project, new SimplexSuite.Core.Video.ExportSettings
        {
            Container = container, VideoCodec = "h264", Preset = "ultrafast", SubtitlePath = srt, Title = "Test",
        }, output, null, default);
        var probe = await SimplexSuite.Core.Media.Ffmpeg.RunAsync(new[] { "-hide_banner", "-i", output }, default);
        Assert.Contains("Subtitle: " + codec, probe.StdErr);
    }
}
