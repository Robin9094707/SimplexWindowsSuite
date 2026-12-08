using System.Text.Json;
using System.Text.Json.Serialization;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

public sealed class PodcastProject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    /// <summary>Sendung/Projekt, zu dem diese Folge gehört (z. B. „Lass mal quatschen“).</summary>
    public Guid? ShowId { get; set; }
    /// <summary>Position bei manueller Sortierung innerhalb der Sendung.</summary>
    public int SortIndex { get; set; }
    /// <summary>Zuletzt im Schnitt angezeigte Stelle – beim nächsten Öffnen geht es dort weiter.</summary>
    public double EditorPlayhead { get; set; }
    /// <summary>Zoom der Timeline (Pixel je Sekunde), 0 = automatisch.</summary>
    public double EditorZoom { get; set; }
    public List<PodcastRecording> Recordings { get; set; } = new();
    public string? LiveLocalModel { get; set; }
    public string? FinalLocalModel { get; set; }
    public bool AutoLocalSummary { get; set; }
    public string LiveTranscriptMode { get; set; } = "off";
    public bool FinalLocalTranscript { get; set; }
    public string? FinalTranscriptProvider { get; set; }
    public string CloudTranscriptionModel { get; set; } = "gpt-4o-mini-transcribe";
    public List<int> ExcludedTranscriptSlots { get; set; } = new();
    public string CloudStreamingModel { get; set; } = "gpt-live-transcribe";
    [JsonIgnore] public string EffectiveFinalProvider => FinalTranscriptProvider ?? (FinalLocalTranscript ? "local" : "off");
    public bool CloudEnabled { get; set; }
    public bool AutoLiveSummary { get; set; }
    public string? SummaryMarkdown { get; set; }
    public string? LastLiveTranscript { get; set; }
    public DateTimeOffset Modified { get; set; }
    /// <summary>Tags und Cover für den Export (MP3/MP4).</summary>
    public EpisodeMetadata? Episode { get; set; }
    /// <summary>Zuletzt exportierte Datei – wird in der Projektübersicht abgespielt.</summary>
    public string? LastExport { get; set; }
    public VideoProject Timeline { get; set; } = new() { Width = 1280, Height = 720 };

    public Track TrackFor(string key, string name, TrackKind kind)
    {
        var existing = Timeline.Tracks.FirstOrDefault(t => t.PodcastKey == key);
        if (existing != null) return existing;
        var track = new Track { Kind = kind, Name = name, PodcastKey = key };
        if (kind == TrackKind.Video)
        {
            int beforeAudio = Timeline.Tracks.FindIndex(t => t.Kind == TrackKind.Audio);
            Timeline.Tracks.Insert(beforeAudio < 0 ? Timeline.Tracks.Count : beforeAudio, track);
        }
        else Timeline.Tracks.Add(track);
        return track;
    }

    public Clip AddMedia(Track track, string path, string name, MediaInfo info, double start,
        string? speaker = null, Guid? sessionId = null, bool voice = false)
    {
        var media = Timeline.Media.FirstOrDefault(m => m.Path == path);
        if (media == null)
        {
            media = new MediaItem
            {
                Path = path, Name = name, Kind = info.Kind, Duration = info.Duration,
                HasAudio = info.HasAudio, HasVideo = info.HasVideo, Width = info.Width,
                Height = info.Height, Fps = info.Fps, Speaker = speaker, SessionId = sessionId,
            };
            Timeline.Media.Add(media);
        }
        var fade = Math.Min(0.028, info.Duration / 3);
        var clip = new Clip
        {
            MediaId = media.Id, Name = name, Start = start, Duration = info.Duration,
            AudioFadeIn = fade, AudioFadeOut = fade, VoiceClarity = voice,
        };
        track.Clips.Add(clip);
        return clip;
    }

    /// <summary>Entfernt einen Zeitbereich auf allen Spuren und hält Bild, Ton und Effekte synchron.</summary>
    public void CutRange(double from, double to, double fade = 0.035)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to <= from || to > Timeline.Duration + 0.001)
            throw new ArgumentException("Wähle einen gültigen Bereich innerhalb der Timeline.");
        foreach (var track in Timeline.Tracks)
        {
            foreach (var clip in track.Clips.ToArray())
            {
                if (clip.End <= from) continue;
                if (clip.Start >= to)
                {
                    if (Math.Abs(clip.Start - to) < 0.001) clip.AudioFadeIn = Math.Max(clip.AudioFadeIn, Math.Min(fade, clip.Duration / 3));
                    clip.Start -= to - from;
                    continue;
                }

                double end = clip.End;
                double fullVolume = clip.Volume;
                double? fullEnd = clip.EndVolume;
                if (end > to)
                {
                    var right = clip.CloneWithNewId();
                    if (fullEnd != null)
                    {
                        right.Volume = clip.VolumeAt((to - clip.Start) / clip.Duration);
                        right.EndVolume = fullEnd;
                    }
                    right.In += (to - clip.Start) * clip.Speed;
                    right.Start = from;
                    right.Duration = end - to;
                    right.FadeIn = 0;
                    right.AudioFadeIn = Math.Min(fade, right.Duration / 3);
                    track.Clips.Add(right);
                }
                if (clip.Start >= from) track.Clips.Remove(clip);
                else
                {
                    if (fullEnd != null) clip.EndVolume = fullVolume + (fullEnd.Value - fullVolume) * Math.Clamp((from - clip.Start) / clip.Duration, 0, 1);
                    clip.Duration = from - clip.Start;
                    clip.FadeOut = 0;
                    clip.AudioFadeOut = Math.Min(fade, clip.Duration / 3);
                }
            }
            foreach (var clip in track.Clips.Where(c => Math.Abs(c.End - from) < 0.001))
                clip.AudioFadeOut = Math.Max(clip.AudioFadeOut, Math.Min(fade, clip.Duration / 3));
            track.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
        }
        Timeline.CutMarkers(from, to);
    }
}

public sealed class PodcastProjects
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _root;
    public PodcastProjects(string? root = null) => _root = root ?? DataLocation.Current.PodcastRoot;
    public string Root => _root;
    public string ProjectDirectory(Guid id) => Path.Combine(_root, "Projekte", id.ToString("N"));
    public string MediaDirectory(Guid id) => Directory.CreateDirectory(Path.Combine(ProjectDirectory(id), "Medien")).FullName;
    public string NewMedia(Guid id, string extension) => Path.Combine(MediaDirectory(id), Guid.NewGuid().ToString("N") + extension);
    /// <summary>Ordner einer Sendung für Cover und Jingles.</summary>
    public string ShowDirectory(Guid id) => Directory.CreateDirectory(Path.Combine(_root, "Sendungen", id.ToString("N"))).FullName;
    public string EffectsDirectory => Directory.CreateDirectory(Path.Combine(_root, "Sounds")).FullName;
    private string PreferencesPath => Path.Combine(_root, "Studio.json");
    private string ProjectPath(Guid id) => Path.Combine(ProjectDirectory(id), "Podcast.json");
    public string PreferencesFile => PreferencesPath;
    public string ProjectFile(Guid id) => ProjectPath(id);

    public IReadOnlyList<PodcastProjectInfo> List()
    {
        var dir = Path.Combine(_root, "Projekte");
        if (!Directory.Exists(dir)) return Array.Empty<PodcastProjectInfo>();
        var projects = new List<PodcastProjectInfo>();
        foreach (var folder in Directory.EnumerateDirectories(dir))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                using var stream = File.OpenRead(ProjectPath(id));
                using var doc = JsonDocument.Parse(stream);
                var node = doc.RootElement;
                projects.Add(Summarize(id, node, ProjectDirectory(id)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException)
            {
                projects.Add(new PodcastProjectInfo(id, "Projekt wiederherstellen", "", File.GetLastWriteTimeUtc(folder)));
            }
        }
        return projects.OrderByDescending(p => p.Modified).ToArray();
    }

    private static PodcastProjectInfo Summarize(Guid id, JsonElement node, string directory)
    {
        static string? Text(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        double duration = 0;
        bool transcribed = false;
        int clips = 0;
        bool video = false;
        if (node.TryGetProperty("Timeline", out var timeline) && timeline.ValueKind == JsonValueKind.Object)
        {
            if (timeline.TryGetProperty("Tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array)
                foreach (var track in tracks.EnumerateArray())
                {
                    if (!track.TryGetProperty("Clips", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                    foreach (var clip in list.EnumerateArray())
                    {
                        clips++;
                        double start = clip.TryGetProperty("Start", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
                        double length = clip.TryGetProperty("Duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
                        duration = Math.Max(duration, start + length);
                    }
                }
            if (timeline.TryGetProperty("Media", out var media) && media.ValueKind == JsonValueKind.Array)
                foreach (var item in media.EnumerateArray())
                {
                    if (item.TryGetProperty("PodcastTranscript", out var t) && t.ValueKind == JsonValueKind.Object) transcribed = true;
                    if (item.TryGetProperty("HasVideo", out var v) && v.ValueKind == JsonValueKind.True) video = true;
                }
        }
        var speakers = new List<string>();
        int takes = 0;
        if (node.TryGetProperty("Recordings", out var recordings) && recordings.ValueKind == JsonValueKind.Array)
            foreach (var take in recordings.EnumerateArray())
            {
                takes++;
                if (take.TryGetProperty("Microphones", out var mics) && mics.ValueKind == JsonValueKind.Array)
                    foreach (var mic in mics.EnumerateArray())
                        if (Text(mic, "Speaker") is { Length: > 0 } speaker && !speakers.Contains(speaker)) speakers.Add(speaker);
            }
        string? cover = null, episodeTitle = null;
        int? episode = null;
        if (node.TryGetProperty("Episode", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            cover = Text(meta, "CoverPath");
            if (cover != null && !Path.IsPathRooted(cover)) cover = Path.Combine(directory, cover);
            episodeTitle = Text(meta, "Title");
            if (meta.TryGetProperty("Episode", out var number) && number.ValueKind == JsonValueKind.Number) episode = number.GetInt32();
        }
        return new PodcastProjectInfo(id, Text(node, "Name") ?? "Podcast", Text(node, "Host") ?? "",
            node.GetProperty("Modified").GetDateTimeOffset(),
            node.TryGetProperty("ShowId", out var group) && group.ValueKind == JsonValueKind.String && group.TryGetGuid(out var showId) ? showId : null)
        {
            SortIndex = node.TryGetProperty("SortIndex", out var order) && order.ValueKind == JsonValueKind.Number ? order.GetInt32() : 0,
            Duration = duration, Takes = takes, Clips = clips, Transcribed = transcribed, HasVideo = video,
            HasSummary = !string.IsNullOrWhiteSpace(Text(node, "SummaryMarkdown")),
            Speakers = speakers, CoverPath = cover != null && File.Exists(cover) ? cover : null,
            LastExport = Text(node, "LastExport") is { } export && File.Exists(export) ? export : null,
            EpisodeTitle = episodeTitle, EpisodeNumber = episode,
            RecordingInterrupted = File.Exists(RecordingJournal.PathFor(directory)),
        };
    }

    public PodcastProject Load(Guid id)
    {
        var path = ProjectPath(id);
        PodcastProject project;
        try { project = ReadProject(path, id); }
        catch (Exception ex) when ((ex is IOException or JsonException) && File.Exists(path + ".bak"))
        {
            project = ReadProject(path + ".bak", id);
        }
        RebaseMedia(project);
        return project;
    }

    /// <summary>
    /// Nach dem Verschieben des Datenordners oder einer Wiederherstellung zeigen gespeicherte Pfade noch auf den alten Ort.
    /// Fehlende Projektmedien werden dann im aktuellen Medienordner des Projekts gesucht.
    /// </summary>
    public int RebaseMedia(PodcastProject project)
    {
        int fixedPaths = 0;
        string? Fix(string? path)
        {
            var rebased = RebasePath(project.Id, path);
            if (rebased != path) fixedPaths++;
            return rebased;
        }
        foreach (var item in project.Timeline.Media)
        {
            item.Path = Fix(item.Path) ?? item.Path;
            item.IsolatedPath = Fix(item.IsolatedPath);
        }
        return fixedPaths;
    }

    /// <summary>Sucht eine Projektdatei, deren gespeicherter Pfad nicht mehr existiert, im aktuellen Medienordner.</summary>
    public string? RebasePath(Guid project, string? path)
    {
        if (string.IsNullOrEmpty(path) || File.Exists(path)) return path;
        var candidate = Path.Combine(ProjectDirectory(project), "Medien", Path.GetFileName(path.Replace('\\', Path.DirectorySeparatorChar)));
        return File.Exists(candidate) ? candidate : path;
    }

    private static PodcastProject ReadProject(string path, Guid id)
    {
        var item = JsonSerializer.Deserialize<PodcastProject>(File.ReadAllText(path), Options);
        if (item == null || item.Id != id) throw new InvalidDataException("Dieses Projekt konnte nicht gelesen werden.");
        return item;
    }

    public void Save(PodcastProject project)
    {
        project.Modified = DateTimeOffset.UtcNow;
        WriteAtomic(ProjectPath(project.Id), project);
    }

    public void Delete(Guid id)
    {
        var trash = Directory.CreateDirectory(Path.Combine(_root, "Gelöschte Projekte")).FullName;
        Directory.Move(ProjectDirectory(id), Path.Combine(trash, $"{id:N}-{Guid.NewGuid():N}"));
    }

    public PodcastPreferences LoadPreferences()
    {
        if (!File.Exists(PreferencesPath)) return new();
        try { return JsonSerializer.Deserialize<PodcastPreferences>(File.ReadAllText(PreferencesPath), Options) ?? new(); }
        catch (JsonException) when (File.Exists(PreferencesPath + ".bak"))
        {
            return JsonSerializer.Deserialize<PodcastPreferences>(File.ReadAllText(PreferencesPath + ".bak"), Options) ?? new();
        }
    }

    public void SavePreferences(PodcastPreferences settings) => WriteAtomic(PreferencesPath, settings);

    private static void WriteAtomic<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed record PodcastProjectInfo(Guid Id, string Name, string Host, DateTimeOffset Modified, Guid? ShowId = null)
{
    public int SortIndex { get; init; }
    public double Duration { get; init; }
    public int Takes { get; init; }
    public int Clips { get; init; }
    public bool Transcribed { get; init; }
    public bool HasSummary { get; init; }
    public bool HasVideo { get; init; }
    public IReadOnlyList<string> Speakers { get; init; } = Array.Empty<string>();
    public string? CoverPath { get; init; }
    public string? LastExport { get; init; }
    public string? EpisodeTitle { get; init; }
    public int? EpisodeNumber { get; init; }
    public bool RecordingInterrupted { get; init; }

    public override string ToString() => string.IsNullOrWhiteSpace(Host) ? Name : $"{Name} · {Host}";
}

public sealed class PodcastPreferences
{
    public Guid? LastProject { get; set; }
    public Guid? HostId { get; set; }
    /// <summary>Sendungen (Projekte) mit ihren Folgen, Covern, Vorlagen und Jingles.</summary>
    public List<PodcastShow> Shows { get; set; } = new();
    /// <summary>Frei belegte Tastenkürzel. null = Standardbelegung.</summary>
    public List<HotkeyBinding>? Hotkeys { get; set; }
    public List<HostProfile> Hosts { get; set; } = new();
    public List<SoundPad> Sounds { get; set; } = new();
    public string? Camera1 { get; set; }
    public string? Camera2 { get; set; }
    /// <summary>null = automatisch: Videopodcast nur, wenn schon eine Kamera gewählt war. Standard ist der reine Audio-Podcast.</summary>
    public bool? VideoPodcast { get; set; }
    [JsonIgnore] public bool IsVideoPodcast => VideoPodcast ?? (Camera1 != null || Camera2 != null);
    public bool HighQuality { get; set; }
    public bool VoiceClarity { get; set; } = true;
    public bool ReduceBleed { get; set; }
    public bool PlaySoundsLive { get; set; }
    /// <summary>16 = kompakt, 24 = Studio (mehr Reserve gegen Übersteuern und Rauschen).</summary>
    public int BitDepth { get; set; } = 24;
    /// <summary>Sekunden Countdown vor dem Aufnahmestart (0 = aus).</summary>
    public int Countdown { get; set; } = 3;
    /// <summary>Sendungsvorlage: Podcastname, Cover, Genre … für alle neuen Exporte.</summary>
    public EpisodeMetadata Show { get; set; } = new();

    public PodcastShow? ShowFor(Guid? id) => id == null ? null : Shows.FirstOrDefault(s => s.Id == id);

    [JsonIgnore] public HostProfile ActiveHost =>
        Hosts.FirstOrDefault(h => h.Id == HostId) ?? Hosts.First();
}

public sealed class HostProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Studio";
    public List<MicrophoneSlot> Mics { get; set; } = Enumerable.Range(1, 4)
        .Select(index => new MicrophoneSlot { Name = $"Mikrofon {index}" }).ToList();
    public override string ToString() => Name;
}

public sealed class MicrophoneSlot
{
    public string? DeviceId { get; set; }
    public string Name { get; set; } = "";
    public bool Muted { get; set; }
    public bool ExcludeFromTranscription { get; set; }
}

public sealed class SoundPad
{
    public int Slot { get; set; }
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public double Duration { get; set; }
}

/// <summary>Eine Sendung („Projekt“) mit beliebig vielen Folgen.</summary>
public sealed class PodcastShow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Quadratisches Cover der Sendung (wird auch für Folgen ohne eigenes Cover genutzt).</summary>
    public string? CoverPath { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Vorlage für die Metadaten aller Folgen dieser Sendung.</summary>
    public EpisodeMetadata Template { get; set; } = new();
    /// <summary>Intro und Outro, die automatisch in neue Folgen gesetzt werden.</summary>
    public ShowJingles Jingles { get; set; } = new();
    /// <summary>number, manual, modified oder name.</summary>
    public string EpisodeOrder { get; set; } = "number";
    public override string ToString() => Name;
}

public sealed record RecordingMicrophone(string Speaker, string DeviceId, string Device, double Seconds);
public sealed record PodcastRecording(Guid Id, double Seconds, IReadOnlyList<RecordingMicrophone> Microphones)
{
    /// <summary>Optionaler Titel der Aufnahme (z. B. von der KI vorgeschlagen).</summary>
    public string? Title { get; init; }
}

public sealed record RecordingTotal(string Name, int Takes, double Seconds);
public sealed record PodcastStatistics(int Projects, int Takes, double Seconds,
    IReadOnlyList<RecordingTotal> Speakers, IReadOnlyList<RecordingTotal> Microphones)
{
    public static PodcastStatistics From(IEnumerable<PodcastProject> projects)
    {
        var episodes = projects.ToArray();
        var takes = episodes.SelectMany(RecordingsIn).ToArray();
        var mics = takes.SelectMany(take => take.Microphones.Select(mic => (take.Id, Mic: mic))).ToArray();
        var speakers = mics.GroupBy(m => m.Mic.Speaker, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new RecordingTotal(g.Key, g.Select(m => m.Id).Distinct().Count(),
                g.GroupBy(m => m.Id).Sum(session => session.Max(m => m.Mic.Seconds))));
        var devices = mics.GroupBy(m => m.Mic.DeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new RecordingTotal(g.Last().Mic.Device, g.Select(m => m.Id).Distinct().Count(), g.Sum(m => m.Mic.Seconds)));
        return new PodcastStatistics(episodes.Length, takes.Length, takes.Sum(t => t.Seconds),
            speakers.OrderByDescending(s => s.Seconds).ToArray(), devices.OrderByDescending(m => m.Seconds).ToArray());
    }

    private static IEnumerable<PodcastRecording> RecordingsIn(PodcastProject project)
    {
        var saved = project.Recordings.Select(r => r.Id).ToHashSet();
        foreach (var take in project.Recordings) yield return take;

        var tracks = project.Timeline.Tracks.Where(t => t.PodcastKey?.StartsWith("mic:", StringComparison.Ordinal) == true)
            .SelectMany(t => t.Clips.Select(c => (MediaId: c.MediaId, Track: t)))
            .GroupBy(c => c.MediaId).ToDictionary(g => g.Key, g => g.First().Track);
        foreach (var session in project.Timeline.Media.Where(m => m.SessionId is Guid id && !saved.Contains(id))
            .GroupBy(m => m.SessionId!.Value))
        {
            var microphones = session.Where(m => m.Speaker != null && tracks.ContainsKey(m.Id))
                .Select(m => new RecordingMicrophone(m.Speaker!, tracks[m.Id].PodcastKey![4..],
                    m.Name + " (ältere Aufnahme)", m.Duration)).ToArray();
            yield return new PodcastRecording(session.Key, session.Max(m => m.Duration), microphones);
        }
    }
}
