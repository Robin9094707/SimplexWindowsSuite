using System.Text.Json;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public class JingleTests
{
    private static PodcastProject Episode(double length = 60)
    {
        var project = new PodcastProject { Name = "Folge" };
        var track = project.TrackFor("mic:1", "Anna", TrackKind.Audio);
        project.AddMedia(track, "anna.wav", "Anna", new MediaInfo { Duration = length, HasAudio = true, Kind = MediaKind.Audio }, 0);
        project.Timeline.Markers.Add(new TimelineMarker { Time = 10, Title = "Thema" });
        return project;
    }

    private static ShowJingles Jingles(double introOverlap = 0, double outroOverlap = 0) => new()
    {
        Intro = new JingleSettings { File = "intro.wav", Name = "Intro", Duration = 8, Overlap = introOverlap, DuckDb = -12, DuckRamp = 1 },
        Outro = new JingleSettings { File = "outro.wav", Name = "Outro", Duration = 10, Overlap = outroOverlap },
    };

    [Fact]
    public void IntroShiftsRecordingAndMarkers()
    {
        var project = Episode();
        var result = PodcastJingles.Apply(project, Jingles());
        Assert.True(result.Intro && result.Outro);
        var voice = project.Timeline.Tracks.First(t => t.PodcastKey == "mic:1").Clips[0];
        Assert.Equal(8, voice.Start, 3);
        Assert.Equal(18, project.Timeline.Markers[0].Time, 3);
        var jingle = project.Timeline.Tracks.First(t => t.PodcastKey == PodcastJingles.TrackKey).Clips;
        Assert.Equal(2, jingle.Count);
        Assert.Equal(68, jingle[1].Start, 3); // Outro direkt nach der Aufnahme
        Assert.Equal(78, project.Timeline.Duration, 3);
    }

    [Fact]
    public void OverlapDucksIntroUnderVoice()
    {
        var project = Episode();
        PodcastJingles.Apply(project, Jingles(introOverlap: 3));
        var voice = project.Timeline.Tracks.First(t => t.PodcastKey == "mic:1").Clips[0];
        Assert.Equal(5, voice.Start, 3);
        var intro = project.Timeline.Tracks.First(t => t.PodcastKey == PodcastJingles.TrackKey).Clips.Where(c => c.Name.StartsWith("Intro")).ToArray();
        Assert.Equal(3, intro.Length);
        Assert.NotNull(intro[1].EndVolume);
        Assert.True(intro[2].Volume < intro[0].Volume / 3); // −12 dB ≈ Faktor 0,25
        Assert.Equal(intro[1].End, intro[2].Start, 3);
        Assert.Equal(intro[2].In, intro[2].Start, 3); // Ausschnitt läuft lückenlos weiter
        Assert.True(intro[2].AudioFadeOut > 0);
    }

    [Fact]
    public void ReapplyDoesNotDoubleShift()
    {
        var project = Episode();
        PodcastJingles.Apply(project, Jingles());
        PodcastJingles.Apply(project, Jingles());
        Assert.Equal(8, project.Timeline.Tracks.First(t => t.PodcastKey == "mic:1").Clips[0].Start, 3);
        PodcastJingles.Remove(project);
        Assert.Equal(0, project.Timeline.Tracks.First(t => t.PodcastKey == "mic:1").Clips[0].Start, 3);
        Assert.Equal(10, project.Timeline.Markers[0].Time, 3);
        Assert.False(PodcastJingles.HasJingles(project));
    }

    [Fact]
    public void CuttingAVolumeRampKeepsTheCurve()
    {
        var project = Episode();
        var track = project.Timeline.Tracks[0];
        var clip = track.Clips[0];
        clip.Volume = 1;
        clip.EndVolume = 0;
        project.CutRange(20, 30);
        var parts = track.Clips.OrderBy(c => c.Start).ToArray();
        Assert.Equal(2, parts.Length);
        Assert.Equal(1 - 20 / 60.0, parts[0].EndVolume!.Value, 3);
        Assert.Equal(1 - 30 / 60.0, parts[1].Volume, 3);
        Assert.Equal(0, parts[1].EndVolume!.Value, 3);
    }
}

public class HotkeyTests
{
    [Fact]
    public void DefaultsCoverAllActionsWithoutConflicts()
    {
        foreach (var preset in HotkeyDefaults.Presets)
        {
            var bindings = HotkeyDefaults.Effective(preset.Create());
            Assert.Equal(HotkeyNames.AllActions().Count(), bindings.Count);
            Assert.Empty(HotkeyDefaults.Conflicts(bindings));
            foreach (var b in bindings.Where(b => b.IsAssigned)) Assert.Null(HotkeyNames.Validate(b.Modifiers, b.Key));
        }
    }

    [Fact]
    public void NullMeansStandardAndNewActionsAreAdded()
    {
        var standard = HotkeyDefaults.Effective(null);
        Assert.Equal("Strg + Umschalt + 1", standard.First(b => b.Action == HotkeyAction.Sound && b.Argument == 1).Gesture);
        var saved = new List<HotkeyBinding> { new() { Action = HotkeyAction.Marker, Modifiers = HotkeyModifiers.Alt, Key = 0x4B } };
        var effective = HotkeyDefaults.Effective(saved);
        Assert.Equal("Alt + K", effective.First(b => b.Action == HotkeyAction.Marker).Gesture);
        Assert.False(effective.First(b => b.Action == HotkeyAction.Sound).IsAssigned);
    }

    [Fact]
    public void ValidationAndConflicts()
    {
        Assert.NotNull(HotkeyNames.Validate(HotkeyModifiers.None, 0x41));
        Assert.Null(HotkeyNames.Validate(HotkeyModifiers.None, 0x7C)); // F13
        Assert.NotNull(HotkeyNames.Validate(HotkeyModifiers.Control, 0x11));
        var a = new HotkeyBinding { Action = HotkeyAction.Sound, Argument = 1, Modifiers = HotkeyModifiers.Control, Key = 0x61 };
        var b = new HotkeyBinding { Action = HotkeyAction.Marker, Modifiers = HotkeyModifiers.Control, Key = 0x61 };
        Assert.Single(HotkeyDefaults.Conflicts(new[] { a, b }));
        Assert.Equal("Strg + Num 1", a.Gesture);
    }
}

public class MicrophoneAssistantTests
{
    private const int Rate = MicrophoneAnalyzer.SampleRate;

    private static float[] Noise(double seconds, double amplitude, int seed = 1)
    {
        var random = new Random(seed);
        var data = new float[(int)(seconds * Rate)];
        for (int i = 0; i < data.Length; i++) data[i] = (float)((random.NextDouble() * 2 - 1) * amplitude);
        return data;
    }

    /// <summary>Sprachähnliches Signal: Grundton mit Obertönen bis 10 kHz, in Silben moduliert.</summary>
    private static float[] Voice(double seconds, double amplitude, float[]? noise = null, double maxHz = 10000)
    {
        var data = new float[(int)(seconds * Rate)];
        for (int i = 0; i < data.Length; i++)
        {
            double t = (double)i / Rate, value = 0;
            for (int h = 1; 140 * h < maxHz; h++) value += Math.Sin(2 * Math.PI * 140 * h * t) / h;
            double syllable = 0.55 + 0.45 * Math.Sin(2 * Math.PI * 3 * t);
            data[i] = (float)(amplitude * value * syllable / 2.2 + (noise != null ? noise[i % noise.Length] : 0));
        }
        return data;
    }

    [Fact]
    public void CleanMicrophoneScoresWell()
    {
        var room = Noise(4, 0.0003);
        var report = MicrophoneAnalyzer.Analyze(room, Voice(6, 0.2, room));
        Assert.True(report.Score >= 75, report.Summary + " / " + string.Join("; ", report.Findings.Select(f => f.Title)));
        Assert.InRange(report.SpeechDb, -30, -8);
        Assert.True(report.SignalToNoise > 40);
    }

    [Fact]
    public void DetectsClippingNoiseHumAndTelephoneSound()
    {
        var clipped = Voice(4, 3).Select(v => Math.Clamp(v, -1f, 1f)).ToArray();
        var hot = MicrophoneAnalyzer.Analyze(Noise(3, 0.0003), clipped);
        Assert.Contains(hot.Findings, f => f.Title == "Übersteuert");

        var noisy = Noise(4, 0.05);
        var loud = MicrophoneAnalyzer.Analyze(noisy, Voice(6, 0.1, noisy));
        Assert.Contains(loud.Findings, f => f.Title.Contains("rauschen", StringComparison.OrdinalIgnoreCase));

        var hum = new float[4 * Rate];
        for (int i = 0; i < hum.Length; i++) hum[i] = (float)(0.01 * Math.Sin(2 * Math.PI * 50 * i / Rate));
        var humming = MicrophoneAnalyzer.Analyze(hum, Voice(6, 0.2, hum));
        Assert.Contains(humming.Findings, f => f.Title.Contains("brummen", StringComparison.OrdinalIgnoreCase));

        var phone = MicrophoneAnalyzer.Analyze(Noise(3, 0.0002), Voice(6, 0.2, maxHz: 3800));
        Assert.Contains(phone.Findings, f => f.Title.Contains("Telefon"));
        Assert.True(phone.BandwidthHz < 7500);
    }

    [Fact]
    public void NoSignalIsAProblem()
    {
        var report = MicrophoneAnalyzer.Analyze(new float[Rate * 2], new float[Rate * 3]);
        Assert.Equal(0, report.Score);
        Assert.Equal(MicCheckSeverity.Problem, report.Findings[0].Severity);
    }
}

public class AiTests
{
    [Fact]
    public void ParsesNamingFromCodeBlock()
    {
        var reply = "Hier ist das Ergebnis:\n```json\n{\"tracks\":[{\"n\":1,\"name\":\"Anna\"},{\"n\":\"2\",\"name\":\" „Gast“ \"}]," +
            "\"takes\":[{\"n\":1,\"name\":\"Begrüßung <b>und</b> Wetter\"}],\"title\":\"Warum wir quatschen\",\"description\":\"Kurz.\",}\n```";
        var result = PodcastAi.ParseNaming(reply);
        Assert.Equal("Anna", result.Tracks[1]);
        Assert.Equal("Gast", result.Tracks[2]);
        Assert.Equal("Begrüßung bund/b Wetter", result.Takes[1]);
        Assert.Equal("Warum wir quatschen", result.Title);
        Assert.False(result.IsEmpty);
        Assert.True(PodcastAi.ParseNaming("keine Ahnung").IsEmpty);
    }

    [Fact]
    public void ReadsChatResponsesAndModels()
    {
        using var chat = JsonDocument.Parse("{\"choices\":[{\"message\":{\"content\":\"<think>hmm</think>\\nHallo\"}}]}");
        Assert.Equal("Hallo", PodcastAi.ReadChatResponse(chat.RootElement));
        using var models = JsonDocument.Parse("{\"data\":[{\"id\":\"a:free\"},{\"id\":\"b\"},{\"id\":\"models/gemini-x\"}]}");
        Assert.Equal(new[] { "a:free" }, PodcastAi.ReadModels(models.RootElement, "openrouter"));
        Assert.Equal(new[] { "gemini-x" }, PodcastAi.ReadModels(models.RootElement, "gemini"));
    }

    [Fact]
    public void LongTranscriptsKeepTheEnd()
    {
        var lines = Enumerable.Range(0, 2000).Select(i => new SpeakerLine(i * 3, i * 3 + 2, "Anna", $"Satz Nummer {i} mit etwas Inhalt", Guid.Empty)).ToArray();
        var text = PodcastAi.Transcript(lines, 4000);
        Assert.True(text.Length <= 4000);
        int last = int.Parse(text.Split('\n')[^1].Split("Nummer ")[1].Split(' ')[0]);
        Assert.True(last > 1800, $"Letzte Zeile: {last}");
    }
}
