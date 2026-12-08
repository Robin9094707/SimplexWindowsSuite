using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public class ResilienceTests
{
    /// <summary>Erkennt pro Sprechabschnitt ein Wort – ohne echtes Modell.</summary>
    private sealed class FakeSession : SpeechSession
    {
        public int Calls;
        public FakeSession() : base(new TranscriptionOptions { UseVad = false }) { }
        public override string EngineName => "Test";
        protected override Task<IReadOnlyList<TranscriptWord>> RecognizeAsync(ReadOnlyMemory<float> samples, CancellationToken ct)
        {
            Calls++;
            double length = (double)samples.Length / Rate;
            return Task.FromResult<IReadOnlyList<TranscriptWord>>(new[] { new TranscriptWord { Start = 0.1, End = length - 0.1, Text = "Wort" + Calls } });
        }
    }

    /// <summary>Alle 10 s ein Satz von 4 s, dazwischen Stille.</summary>
    private static float[] Speech(double seconds)
    {
        var data = new float[(int)(seconds * 16000)];
        for (int i = 0; i < data.Length; i++)
        {
            double t = (double)i / 16000;
            if (t % 10 is >= 2 and < 6) data[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 220 * t));
        }
        return data;
    }

    private static Func<double, double, CancellationToken, Task<float[]>> Reader(float[] all) => (offset, length, _) =>
    {
        int start = (int)(offset * 16000), count = Math.Min(all.Length - start, (int)Math.Ceiling(length * 16000));
        return Task.FromResult(all.AsSpan(start, Math.Max(0, count)).ToArray());
    };

    [Fact]
    public async Task LongTranscriptionReportsTextCheckpointsAndResumes()
    {
        var audio = Speech(100);
        var pieces = new List<TranscriptionPiece>();
        var checkpoints = new List<TranscriptionCheckpoint>();
        var progress = new List<double>();
        await using var session = new FakeSession();
        var full = await session.ProcessLongAsync(Reader(audio), 100, new SyncProgress(progress.Add), CancellationToken.None,
            batchSeconds: 30, checkpoint: checkpoints.Add, onText: pieces.Add);
        Assert.Equal(10, full.Words.Count);
        Assert.Equal(10, pieces.Count);
        Assert.All(pieces, p => Assert.InRange(p.Words[0].Start, p.Start - 0.5, p.End));
        Assert.Contains(pieces, p => p.Start > 60);
        Assert.True(checkpoints.Count >= 2);
        Assert.True(progress.Count > checkpoints.Count, "Fortschritt muss auch innerhalb eines Blocks steigen.");
        Assert.Equal(progress.OrderBy(v => v), progress);

        // Abbruch nach dem zweiten Block simulieren und mit dem Zwischenstand fortsetzen.
        var resumeFrom = checkpoints[1];
        await using var second = new FakeSession();
        var resumed = await second.ProcessLongAsync(Reader(audio), 100, null, CancellationToken.None, batchSeconds: 30, resume: resumeFrom);
        Assert.Equal(full.Words.Select(w => Math.Round(w.Start, 2)), resumed.Words.Select(w => Math.Round(w.Start, 2)));
        Assert.True(second.Calls < 10, "Fertige Blöcke dürfen nicht erneut erkannt werden.");
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public void TrackerEstimatesRemainingTime()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var tracker = new TranscriptionTracker(600, () => now);
        Assert.Null(tracker.Remaining);
        for (int i = 1; i <= 10; i++)
        {
            now = now.AddSeconds(5);
            tracker.Report(i * 20); // 4× Echtzeit
        }
        Assert.InRange(tracker.Fraction, 0.33, 0.34);
        Assert.InRange(tracker.Speed!.Value, 3.9, 4.1);
        Assert.InRange(tracker.Remaining!.Value.TotalSeconds, 95, 105);
        Assert.Equal("noch ca. 2 Min.", TranscriptionTracker.FormatRemaining(tracker.Remaining));
        Assert.Equal("noch ca. 1 Std. 5 Min.", TranscriptionTracker.FormatRemaining(TimeSpan.FromMinutes(65)));
        Assert.Contains("4,0×", TranscriptionTracker.FormatSpeed(4));
    }

    private static string TempDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "lmq-test-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Schreibt ein WAV wie nach einem Absturz: Längenfelder stehen noch auf 0.</summary>
    private static void BrokenWav(string path, double seconds, int rate = 48000, int bytesPerSample = 3)
    {
        using var file = File.Create(path);
        using var w = new BinaryWriter(file);
        w.Write("RIFF"u8.ToArray()); w.Write(0); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate);
        w.Write(rate * bytesPerSample); w.Write((short)bytesPerSample); w.Write((short)(bytesPerSample * 8));
        w.Write("data"u8.ToArray()); w.Write(0);
        w.Write(new byte[(int)(seconds * rate) * bytesPerSample + 1]); // ein halbes Sample zu viel
    }

    [Fact]
    public void WavRepairRestoresLength()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "a.wav");
        BrokenWav(path, 2.5);
        var info = WavRepair.Fix(path);
        Assert.Equal(2.5, info.Duration, 3);
        Assert.Equal(48000, info.SampleRate);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(2.5 * 48000 * 3, BitConverter.ToUInt32(bytes, 40));
        Assert.Equal(36 + 2.5 * 48000 * 3, BitConverter.ToUInt32(bytes, 4));
        Assert.Equal(2.5, WavRepair.Fix(path).Duration, 3); // zweiter Aufruf ändert nichts
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task InterruptedRecordingIsRecoveredIntoProject()
    {
        var root = TempDir();
        var store = new PodcastProjects(root);
        var project = new PodcastProject { Name = "Folge 1" };
        store.Save(project);
        var first = store.NewMedia(project.Id, ".wav");
        var second = store.NewMedia(project.Id, ".wav");
        BrokenWav(first, 12);
        BrokenWav(second, 11.5);
        var journal = new RecordingJournal
        {
            ProjectId = project.Id, TakeId = Guid.NewGuid(), TakeBase = 0, VoiceClarity = true,
            Files =
            {
                new JournalFile { Key = "mic:a", Name = "Anna", Path = first, Voice = true, Offset = 0.2 },
                new JournalFile { Key = "mic:b", Name = "Ben", Path = second, Voice = true },
            },
            Markers = { 5 },
        };
        journal.Save(store.ProjectDirectory(project.Id));
        Assert.Single(RecordingRecovery.Pending(store));
        Assert.True(store.List()[0].RecordingInterrupted);

        var result = await RecordingRecovery.RecoverAsync(store, project.Id, null);
        Assert.NotNull(result);
        Assert.Equal(2, result!.Files);
        Assert.InRange(result.Seconds, 12.1, 12.3);
        var loaded = store.Load(project.Id);
        Assert.Equal(2, loaded.Timeline.Tracks.Count);
        Assert.Single(loaded.Recordings);
        Assert.Single(loaded.Timeline.Markers);
        var ben = loaded.Timeline.Tracks.Single(t => t.Name == "Ben").Clips.Single();
        Assert.InRange(ben.Start, 0.6, 0.8); // aus dem gemeinsamen Ende zurückgerechnet
        Assert.Empty(RecordingRecovery.Pending(store));
        Assert.Null(await RecordingRecovery.RecoverAsync(store, project.Id, null));

        var info = store.List()[0];
        Assert.InRange(info.Duration, 12.1, 12.3);
        Assert.Equal(1, info.Takes);
        Assert.Equal(new[] { "Anna", "Ben" }, info.Speakers);
        Directory.Delete(root, true);
    }

    [Fact]
    public void ExportWritesTagsAndCover()
    {
        var dir = TempDir();
        var cover = Path.Combine(dir, "Cover.jpg");
        File.WriteAllBytes(cover, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        var meta = new EpisodeMetadata { Title = "Folge 3", Episode = 3, Season = 1, Description = "Zeile 1\nZeile 2", CoverPath = cover }
            .WithDefaults(new EpisodeMetadata { Show = "Lass mal quatschen", Artist = "Team", Genre = "Podcast" });
        Assert.Equal("Lass mal quatschen", meta.Show);

        var graph = new RenderGraph { WorkDir = dir, Duration = 10, FilterComplex = "[0:a]anull[a]", AudioLabel = "a" };
        graph.InputArgs.AddRange(new[] { "-i", "in.wav" });
        var mp3 = new ExportSettings { Container = "mp3", CoverPath = cover, Metadata = meta.ToTags("mp3", "Projekt") };
        var args = RenderGraphBuilder.ExportArgs(graph, mp3, "out.mp3");
        string line = string.Join(" ", args);
        Assert.Contains("-i " + cover, line);
        Assert.Contains("-map 1:v:0", line);
        Assert.Contains("-disposition:v:0 attached_pic", line);
        Assert.Contains("album=Lass mal quatschen", args);
        Assert.Contains("track=3", args);
        Assert.Contains("comment=Zeile 1 Zeile 2", args);

        var video = new RenderGraph { WorkDir = dir, Duration = 10, FilterComplex = "[0:v]null[v];[0:a]anull[a]", VideoLabel = "v", AudioLabel = "a" };
        video.InputArgs.AddRange(new[] { "-i", "in.mp4" });
        var mp4 = new ExportSettings { Container = "mp4", CoverPath = cover, Metadata = meta.ToTags("mp4", "Projekt") };
        var videoArgs = RenderGraphBuilder.ExportArgs(video, mp4, "out.mp4");
        Assert.Contains("-disposition:v:1", videoArgs);
        Assert.Contains("episode_id=S01E03", videoArgs);
        Assert.Contains("description=Zeile 1\nZeile 2", videoArgs);

        var wav = RenderGraphBuilder.ExportArgs(graph, new ExportSettings { Container = "wav", CoverPath = cover }, "out.wav");
        Assert.DoesNotContain("attached_pic", wav);
        Directory.Delete(dir, true);
    }
}

public class CleanupTests
{
    private static (PodcastProject Project, Transcript A, Transcript B) TwoSpeakers()
    {
        var project = new PodcastProject { Name = "Test" };
        var info = new MediaInfo { Duration = 30, Kind = MediaKind.Audio, HasAudio = true };
        var a = project.AddMedia(project.TrackFor("mic:a", "Anna", TrackKind.Audio), "a.wav", "Anna", info, 0, "Anna");
        var b = project.AddMedia(project.TrackFor("mic:b", "Ben", TrackKind.Audio), "b.wav", "Ben", info, 0, "Ben");
        var ta = new Transcript();
        var tb = new Transcript();
        project.Timeline.FindMedia(a.MediaId)!.PodcastTranscript = ta;
        project.Timeline.FindMedia(b.MediaId)!.PodcastTranscript = tb;
        return (project, ta, tb);
    }

    private static TranscriptWord W(double start, double end, string text) => new() { Start = start, End = end, Text = text };

    [Fact]
    public void LongPausesAreShortenedOnlyWhenNobodySpeaks()
    {
        var (project, anna, ben) = TwoSpeakers();
        anna.Words.AddRange(new[] { W(1, 1.5, "Hallo"), W(1.6, 2, "Ben."), W(8, 8.5, "Und"), W(8.6, 9, "jetzt?") });
        ben.Words.AddRange(new[] { W(3, 3.5, "Hi"), W(3.6, 4, "Anna.") });
        var pauses = PodcastCleanup.FindPauses(project.Timeline, 1.5, 0.6);
        var pause = Assert.Single(pauses); // 2–3 s ist zu kurz, 4–8 s wird gekürzt
        Assert.Equal(4.3, pause.Start, 3);
        Assert.Equal(7.7, pause.End, 3);
        double before = project.Timeline.Duration;
        double removed = PodcastCleanup.Apply(project, pauses);
        Assert.Equal(3.4, removed, 3);
        Assert.Equal(before - 3.4, project.Timeline.Duration, 3);
        Assert.Empty(PodcastCleanup.FindPauses(project.Timeline, 1.5, 0.6));
    }

    [Fact]
    public void FillersAreRemovedUnlessSomeoneElseTalks()
    {
        var (project, anna, ben) = TwoSpeakers();
        anna.Words.AddRange(new[] { W(1, 1.4, "Also"), W(1.6, 1.9, "ähm,"), W(2.1, 2.5, "genau."), W(5, 5.3, "äh") });
        ben.Words.AddRange(new[] { W(5.1, 5.6, "Moment") });
        var fillers = PodcastCleanup.FindFillers(project.Timeline, new[] { "äh", "ähm" });
        var cut = Assert.Single(fillers); // „äh“ bei 5 s überlappt mit Ben
        Assert.Equal(1.6, cut.Start, 3);
        Assert.Equal(CleanupKind.Filler, cut.Kind);
        PodcastCleanup.Apply(project, fillers);
        var words = PodcastMedia.SpeakerLines(project.Timeline).SelectMany(l => l.Words).Select(w => w.Text).ToArray();
        Assert.DoesNotContain("ähm,", words);
        Assert.Contains("genau.", words);
        Assert.Contains("Moment", words);
    }
}
