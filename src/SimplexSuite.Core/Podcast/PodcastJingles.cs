using SimplexSuite.Core.Media;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

/// <summary>Ein Intro- oder Outro-Jingle mit Lautstärke, Blenden und optionaler Unterlegung unter der Stimme.</summary>
public sealed class JingleSettings
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";
    /// <summary>Kopie im Sendungsordner (48 kHz WAV).</summary>
    public string File { get; set; } = "";
    /// <summary>Gesamtlänge der Datei in Sekunden.</summary>
    public double Duration { get; set; }
    /// <summary>Verwendeter Ausschnitt: Startpunkt in der Datei.</summary>
    public double Trim { get; set; }
    /// <summary>Verwendete Länge (0 = bis zum Dateiende).</summary>
    public double Length { get; set; }
    /// <summary>Grundlautstärke in dB (0 = Original).</summary>
    public double VolumeDb { get; set; } = -2;
    public double FadeIn { get; set; } = 0.3;
    public double FadeOut { get; set; } = 1.5;
    /// <summary>Wie lange der Jingle unter der Stimme weiterläuft (Intro) bzw. schon vorher beginnt (Outro). 0 = nacheinander.</summary>
    public double Overlap { get; set; }
    /// <summary>Um so viele dB wird der Jingle leiser, sobald gesprochen wird.</summary>
    public double DuckDb { get; set; } = -15;
    /// <summary>Dauer des Übergangs von laut auf leise.</summary>
    public double DuckRamp { get; set; } = 1.2;

    public double EffectiveLength => Math.Max(0, Length > 0 ? Math.Min(Length, Duration - Trim) : Duration - Trim);

    public JingleSettings Clone() => (JingleSettings)MemberwiseClone();
}

/// <summary>Standard-Jingles einer Sendung.</summary>
public sealed class ShowJingles
{
    public JingleSettings? Intro { get; set; }
    public JingleSettings? Outro { get; set; }
    /// <summary>Neue Folgen bekommen Intro und Outro automatisch nach der ersten Aufnahme.</summary>
    public bool AutoApply { get; set; } = true;

    public bool HasAny => Intro is { Enabled: true } i && i.EffectiveLength > 0.05 || Outro is { Enabled: true } o && o.EffectiveLength > 0.05;
}

public sealed record JingleResult(bool Intro, bool Outro, double Shift);

/// <summary>Setzt Intro und Outro einer Sendung in die Timeline einer Folge – erneut anwendbar, ohne Aufnahmen zu verlieren.</summary>
public static class PodcastJingles
{
    public const string TrackKey = "jingle";
    private const string IntroTag = "Intro", OutroTag = "Outro";

    public static double Linear(double db) => Math.Pow(10, db / 20);

    public static bool HasJingles(PodcastProject project) =>
        project.Timeline.Tracks.Any(t => t.PodcastKey == TrackKey && t.Clips.Count > 0);

    /// <summary>Ende der eigentlichen Aufnahmen (ohne Outro) – dort beginnt die nächste Aufnahme.</summary>
    public static double ContentEnd(VideoProject timeline) =>
        timeline.Tracks.Where(t => t.PodcastKey != TrackKey).SelectMany(t => t.Clips).Select(c => c.End)
            .Concat(timeline.Tracks.Where(t => t.PodcastKey == TrackKey).SelectMany(t => t.Clips).Where(c => c.Name.StartsWith(IntroTag, StringComparison.Ordinal)).Select(c => c.End))
            .DefaultIfEmpty(0).Max();

    /// <summary>Entfernt Intro und Outro und schiebt die Aufnahmen wieder an den Anfang.</summary>
    public static void Remove(PodcastProject project)
    {
        var timeline = project.Timeline;
        var track = timeline.Tracks.FirstOrDefault(t => t.PodcastKey == TrackKey);
        var ids = track?.Clips.Select(c => c.MediaId).ToHashSet() ?? new HashSet<Guid>();
        track?.Clips.Clear();
        double shift = timeline.JingleShift;
        if (shift > 0)
        {
            double earliest = timeline.Tracks.Where(t => t.PodcastKey != TrackKey).SelectMany(t => t.Clips)
                .Select(c => c.Start).DefaultIfEmpty(shift).Min();
            shift = Math.Min(shift, earliest);
            Shift(timeline, -shift);
        }
        timeline.JingleShift = 0;
        timeline.Media.RemoveAll(m => ids.Contains(m.Id) && !timeline.Tracks.SelectMany(t => t.Clips).Any(c => c.MediaId == m.Id));
    }

    /// <summary>Ersetzt vorhandene Jingles durch die Einstellungen der Sendung.</summary>
    public static JingleResult Apply(PodcastProject project, ShowJingles jingles)
    {
        Remove(project);
        var timeline = project.Timeline;
        var intro = Usable(jingles.Intro);
        var outro = Usable(jingles.Outro);
        if (intro == null && outro == null) return new JingleResult(false, false, 0);
        var track = project.TrackFor(TrackKey, "Intro & Outro", TrackKind.Audio);
        bool hasContent = timeline.Tracks.Any(t => t != track && t.Clips.Count > 0);

        double shift = 0;
        if (intro != null)
        {
            double length = intro.EffectiveLength;
            double overlap = hasContent ? Math.Clamp(intro.Overlap, 0, length) : 0;
            shift = length - overlap;
            Shift(timeline, shift);
            timeline.JingleShift = shift;
            Place(timeline, track, intro, 0, length, duckFrom: overlap > 0.05 ? shift : null, outro: false, IntroTag);
        }
        if (outro != null)
        {
            double length = outro.EffectiveLength;
            double end = timeline.Tracks.Where(t => t != track).SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(shift).Max();
            if (intro != null) end = Math.Max(end, intro.EffectiveLength);
            double overlap = hasContent ? Math.Clamp(outro.Overlap, 0, Math.Min(length, Math.Max(0, end - shift))) : 0;
            double start = end - overlap;
            Place(timeline, track, outro, start, length, duckFrom: overlap > 0.05 ? end : null, outro: true, OutroTag);
        }
        track.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
        return new JingleResult(intro != null, outro != null, shift);
    }

    private static JingleSettings? Usable(JingleSettings? jingle) =>
        jingle is { Enabled: true } j && j.EffectiveLength > 0.05 && !string.IsNullOrEmpty(j.File) ? j : null;

    /// <summary>
    /// Legt den Jingle als bis zu drei Clips an: laut, Übergang (Lautstärkeverlauf) und leise unter der Stimme.
    /// Beim Outro ist die Reihenfolge umgekehrt: zuerst leise unter der Stimme, dann laut.
    /// </summary>
    private static void Place(VideoProject timeline, Track track, JingleSettings jingle, double start, double length, double? duckFrom, bool outro, string tag)
    {
        var media = MediaFor(timeline, jingle);
        double loud = Linear(jingle.VolumeDb), quiet = Linear(jingle.VolumeDb + Math.Min(0, jingle.DuckDb));
        var pieces = new List<(double From, double To, double Volume, double? EndVolume)>();
        double end = start + length;
        if (duckFrom is not double voice)
            pieces.Add((start, end, loud, null));
        else if (!outro)
        {
            double ramp = Math.Min(Math.Max(0.1, jingle.DuckRamp), Math.Max(0.1, voice - start));
            double rampStart = Math.Max(start, voice - ramp);
            pieces.Add((start, rampStart, loud, null));
            pieces.Add((rampStart, voice, loud, quiet));
            pieces.Add((voice, end, quiet, null));
        }
        else
        {
            double ramp = Math.Min(Math.Max(0.1, jingle.DuckRamp), Math.Max(0.1, end - voice));
            double rampEnd = Math.Min(end, voice + ramp);
            pieces.Add((start, voice, quiet, null));
            pieces.Add((voice, rampEnd, quiet, loud));
            pieces.Add((rampEnd, end, loud, null));
        }
        pieces.RemoveAll(p => p.To - p.From < 0.02);
        for (int i = 0; i < pieces.Count; i++)
        {
            var (from, to, volume, endVolume) = pieces[i];
            var clip = new Clip
            {
                MediaId = media.Id, Name = pieces.Count == 1 ? $"{tag} · {jingle.Name}" : $"{tag} · {jingle.Name} ({i + 1}/{pieces.Count})",
                Start = from, Duration = to - from, In = jingle.Trim + (from - start),
                Volume = volume, EndVolume = endVolume,
            };
            if (i == 0) clip.AudioFadeIn = Math.Min(Math.Max(0.01, jingle.FadeIn), clip.Duration);
            if (i == pieces.Count - 1) clip.AudioFadeOut = Math.Min(Math.Max(0.01, jingle.FadeOut), clip.Duration);
            track.Clips.Add(clip);
        }
    }

    private static MediaItem MediaFor(VideoProject timeline, JingleSettings jingle)
    {
        var media = timeline.Media.FirstOrDefault(m => string.Equals(m.Path, jingle.File, StringComparison.OrdinalIgnoreCase));
        if (media != null) return media;
        media = new MediaItem
        {
            Path = jingle.File, Name = string.IsNullOrWhiteSpace(jingle.Name) ? Path.GetFileNameWithoutExtension(jingle.File) : jingle.Name,
            Kind = MediaKind.Audio, HasAudio = true, Duration = jingle.Duration,
        };
        timeline.Media.Add(media);
        return media;
    }

    private static void Shift(VideoProject timeline, double delta)
    {
        if (Math.Abs(delta) < 1e-6) return;
        foreach (var track in timeline.Tracks.Where(t => t.PodcastKey != TrackKey))
            foreach (var clip in track.Clips) clip.Start = Math.Max(0, clip.Start + delta);
        foreach (var marker in timeline.Markers) marker.Time = Math.Max(0, marker.Time + delta);
    }
}
