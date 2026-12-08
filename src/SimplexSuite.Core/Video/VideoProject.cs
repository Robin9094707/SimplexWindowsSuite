using System.Text.Json;
using System.Text.Json.Serialization;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Audio;

namespace SimplexSuite.Core.Video;

public enum TrackKind { Video, Audio, Text }

public sealed class MediaItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public MediaKind Kind { get; set; }
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public bool HasAudio { get; set; }
    public bool HasVideo { get; set; }
    public string? Speaker { get; set; }
    public Guid? SessionId { get; set; }
    public string? IsolatedPath { get; set; }
    public bool TranscriptUsesSegments { get; set; }
    public Transcript? PodcastTranscript { get; set; }
    /// <summary>Namen der automatisch erkannten Sprecher, wenn mehrere Personen auf einer Spur sprechen (Wort → Speaker-Index).</summary>
    public Dictionary<int, string>? SpeakerNames { get; set; }
    [JsonIgnore] public string? ThumbnailPath { get; set; }
    [JsonIgnore] public float[]? Peaks { get; set; }   // 50 pro Sekunde
}

public sealed class Track
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public TrackKind Kind { get; set; }
    public bool Muted { get; set; }
    public bool Hidden { get; set; }
    public bool Locked { get; set; }
    public double Volume { get; set; } = 1;
    public string? PodcastKey { get; set; }
    public List<Clip> Clips { get; set; } = new();
}

public sealed class Clip
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MediaId { get; set; }
    public string Name { get; set; } = "";

    // Zeit
    public double Start { get; set; }
    public double In { get; set; }
    public double Duration { get; set; } = 5;
    public double Speed { get; set; } = 1;
    [JsonIgnore] public double End => Start + Duration;

    // Bild
    public double Opacity { get; set; } = 1;
    public double Scale { get; set; } = 1;
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double Rotation { get; set; }
    public bool FlipH { get; set; }
    public bool FlipV { get; set; }
    public double CropLeft { get; set; }
    public double CropTop { get; set; }
    public double CropRight { get; set; }
    public double CropBottom { get; set; }
    public bool Fill { get; set; }

    // Farbe
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public double Gamma { get; set; } = 1;
    public double Hue { get; set; }
    public double Temperature { get; set; }
    public double Blur { get; set; }
    public double Sharpen { get; set; }
    public double Vignette { get; set; }

    // Chroma Key
    public bool ChromaKey { get; set; }
    public string ChromaColor { get; set; } = "#00FF00";
    public double ChromaSimilarity { get; set; } = 0.15;
    public double ChromaBlend { get; set; } = 0.05;

    // Übergänge
    public double FadeIn { get; set; }
    public double FadeOut { get; set; }

    // Audio
    public double Volume { get; set; } = 1;
    /// <summary>Lautstärke am Clipende für einen gleichmäßigen Verlauf (z. B. Jingle unter die Stimme absenken). null = konstant.</summary>
    public double? EndVolume { get; set; }
    public string? SoundPreset { get; set; }
    public double AudioFadeIn { get; set; }
    public double AudioFadeOut { get; set; }
    public bool MuteAudio { get; set; }
    public bool Denoise { get; set; }
    public bool VoiceClarity { get; set; }
    public string? SpeakerOverride { get; set; }
    public bool UseIsolation { get; set; } = true;

    // Text
    public string Text { get; set; } = "";
    public string FontFamily { get; set; } = "Segoe UI";
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public double FontSize { get; set; } = 72;
    public string FontColor { get; set; } = "#FFFFFF";
    public bool Box { get; set; }
    public string BoxColor { get; set; } = "#000000";
    public double BoxOpacity { get; set; } = 0.6;
    public double BoxPadding { get; set; } = 18;
    public double OutlineWidth { get; set; } = 3;
    public string OutlineColor { get; set; } = "#000000";
    public double ShadowOffset { get; set; }
    public double TextX { get; set; } = 0.5;
    public double TextY { get; set; } = 0.5;
    public double LineSpacing { get; set; }

    /// <summary>Lautstärke an einer Stelle des Clips (0 = Anfang, 1 = Ende).</summary>
    public double VolumeAt(double fraction) =>
        EndVolume is double end ? Volume + (end - Volume) * Math.Clamp(fraction, 0, 1) : Volume;

    /// <summary>Teilt einen Lautstärkeverlauf auf zwei Hälften auf (linker Clip endet, rechter beginnt bei <paramref name="fraction"/>).</summary>
    public void SplitVolume(Clip right, double fraction)
    {
        if (EndVolume is not double end) return;
        double middle = VolumeAt(fraction);
        right.Volume = middle;
        right.EndVolume = end;
        EndVolume = middle;
    }

    public Clip CloneWithNewId()
    {
        var json = JsonSerializer.Serialize(this);
        var c = JsonSerializer.Deserialize<Clip>(json)!;
        c.Id = Guid.NewGuid();
        return c;
    }
}

public sealed class TimelineMarker
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public double Time { get; set; }
    public string Title { get; set; } = "";
}

public sealed class VideoProject
{
    public bool PodcastKaraoke { get; set; }
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public double Fps { get; set; } = 30;
    public string Background { get; set; } = "#000000";
    public List<MediaItem> Media { get; set; } = new();
    /// <summary>Spuren von oben nach unten (oberste Spur wird zuletzt, also oben, gezeichnet).</summary>
    public List<Track> Tracks { get; set; } = new();
    /// <summary>Kapitelmarken (Zeit in der Timeline). Werden beim Export als MP3/M4A/MP4-Kapitel geschrieben.</summary>
    public List<TimelineMarker> Markers { get; set; } = new();
    /// <summary>Wie weit die Aufnahmen für das Intro nach hinten geschoben wurden (gehört zur Timeline, damit Rückgängig passt).</summary>
    public double JingleShift { get; set; }

    [JsonIgnore] public double Duration => Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();

    public static VideoProject CreateDefault()
    {
        var p = new VideoProject();
        p.Tracks.Add(new Track { Name = "Text 1", Kind = TrackKind.Text });
        p.Tracks.Add(new Track { Name = "Video 2", Kind = TrackKind.Video });
        p.Tracks.Add(new Track { Name = "Video 1", Kind = TrackKind.Video });
        p.Tracks.Add(new Track { Name = "Audio 1", Kind = TrackKind.Audio });
        p.Tracks.Add(new Track { Name = "Audio 2", Kind = TrackKind.Audio });
        return p;
    }

    public MediaItem? FindMedia(Guid id) => Media.FirstOrDefault(m => m.Id == id);

    public (Track Track, Clip Clip)? FindClip(Guid id)
    {
        foreach (var t in Tracks)
            foreach (var c in t.Clips)
                if (c.Id == id) return (t, c);
        return null;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);
    public static VideoProject FromJson(string json) => JsonSerializer.Deserialize<VideoProject>(json, JsonOpts) ?? CreateDefault();

    public VideoProject DeepClone()
    {
        var clone = FromJson(ToJson());
        foreach (var m in clone.Media)
        {
            var src = FindMedia(m.Id);
            if (src != null) { m.ThumbnailPath = src.ThumbnailPath; m.Peaks = src.Peaks; }
        }
        return clone;
    }

    /// <summary>Teilt einen Clip an der Zeit t (Timeline).</summary>
    public Clip? Split(Track track, Clip clip, double t)
    {
        if (t <= clip.Start + 0.01 || t >= clip.End - 0.01) return null;
        var right = clip.CloneWithNewId();
        double leftDur = t - clip.Start;
        right.Start = t;
        right.In = clip.In + leftDur * clip.Speed;
        right.Duration = clip.Duration - leftDur;
        right.FadeIn = 0; right.AudioFadeIn = 0;
        clip.SplitVolume(right, leftDur / clip.Duration);
        clip.Duration = leftDur;
        clip.FadeOut = 0; clip.AudioFadeOut = 0;
        track.Clips.Add(right);
        track.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
        return right;
    }

    /// <summary>Entfernt Lücke: verschiebt alle Clips nach t um delta (für Ripple-Löschen).</summary>
    public void Ripple(double fromTime, double delta)
    {
        foreach (var t in Tracks)
            foreach (var c in t.Clips)
                if (c.Start >= fromTime - 1e-6) c.Start = Math.Max(0, c.Start + delta);
        foreach (var m in Markers)
            if (m.Time >= fromTime - 1e-6) m.Time = Math.Max(0, m.Time + delta);
    }

    /// <summary>Verschiebt Marken nach dem Entfernen von [from, to); Marken im Bereich landen am Schnittpunkt.</summary>
    public void CutMarkers(double from, double to)
    {
        foreach (var m in Markers)
        {
            if (m.Time >= to) m.Time -= to - from;
            else if (m.Time > from) m.Time = from;
        }
        // Doppelte Marken an derselben Stelle zusammenfassen
        Markers = Markers.GroupBy(m => Math.Round(m.Time, 2)).Select(g => g.First()).OrderBy(m => m.Time).ToList();
    }

    public TimelineMarker AddMarker(double time, string? title = null)
    {
        var marker = new TimelineMarker { Time = Math.Max(0, time), Title = string.IsNullOrWhiteSpace(title) ? $"Kapitel {Markers.Count + 1}" : title.Trim() };
        Markers.Add(marker);
        Markers.Sort((a, b) => a.Time.CompareTo(b.Time));
        return marker;
    }

    /// <summary>Kapitel für einen Exportbereich (Zeiten relativ zum Bereichsbeginn). Fügt ein Startkapitel hinzu, falls nötig.</summary>
    public List<(double Time, string Title)> ChaptersFor(double start, double end)
    {
        var inside = Markers.Where(m => m.Time >= start - 1e-6 && m.Time < end - 1).OrderBy(m => m.Time)
            .Select(m => (Math.Max(0, m.Time - start), m.Title)).ToList();
        if (inside.Count == 0) return inside;
        if (inside[0].Item1 > 0.5) inside.Insert(0, (0, "Intro"));
        else inside[0] = (0, inside[0].Title);
        return inside;
    }
}
