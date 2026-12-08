using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

/// <summary>Eine Datei, in die eine laufende Aufnahme gerade schreibt.</summary>
public sealed class JournalFile
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool Voice { get; set; }
    /// <summary>Startzeit der Spur im Take in Sekunden (-1 = noch unbekannt).</summary>
    public double Offset { get; set; } = -1;
    public string? Device { get; set; }
}

/// <summary>
/// Absturzsicherung: Während einer Aufnahme liegt im Projektordner ein kleines Protokoll.
/// Endet das Programm unerwartet, werden die Dateien beim nächsten Start repariert und ins Projekt übernommen.
/// </summary>
public sealed class RecordingJournal
{
    public const string FileName = "Aufnahme.laufend.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public Guid ProjectId { get; set; }
    public Guid TakeId { get; set; }
    public double TakeBase { get; set; }
    public bool VoiceClarity { get; set; }
    public DateTimeOffset Started { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.UtcNow;
    public double Elapsed { get; set; }
    public List<JournalFile> Files { get; set; } = new();
    /// <summary>Kapitelmarken relativ zum Take-Beginn.</summary>
    public List<double> Markers { get; set; } = new();

    public static string PathFor(string projectDirectory) => System.IO.Path.Combine(projectDirectory, FileName);

    public void Save(string projectDirectory)
    {
        Updated = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(projectDirectory);
        var path = PathFor(projectDirectory);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }

    public static RecordingJournal? Load(string projectDirectory)
    {
        var path = PathFor(projectDirectory);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<RecordingJournal>(File.ReadAllText(path), Json); }
        catch (JsonException) { return null; }
    }

    public static void Delete(string projectDirectory)
    {
        try { File.Delete(PathFor(projectDirectory)); } catch (IOException) { }
    }
}

public sealed record RecoveredRecording(Guid ProjectId, string ProjectName, double Seconds, int Files);

public static class RecordingRecovery
{
    /// <summary>Projekte mit einer nicht sauber beendeten Aufnahme.</summary>
    public static IReadOnlyList<Guid> Pending(PodcastProjects store) =>
        store.List().Where(p => File.Exists(RecordingJournal.PathFor(store.ProjectDirectory(p.Id)))).Select(p => p.Id).ToArray();

    /// <summary>Repariert die Dateien einer abgebrochenen Aufnahme und fügt sie dem Projekt hinzu.</summary>
    /// <param name="probe">Liest Videodateien (Kameras); null = Videospuren werden nur behalten, nicht eingefügt.</param>
    public static async Task<RecoveredRecording?> RecoverAsync(PodcastProjects store, Guid projectId,
        Func<string, CancellationToken, Task<MediaInfo>>? probe, CancellationToken ct = default)
    {
        var directory = store.ProjectDirectory(projectId);
        var journal = RecordingJournal.Load(directory);
        if (journal == null) { RecordingJournal.Delete(directory); return null; }
        var project = store.Load(projectId);
        if (project.Recordings.Any(r => r.Id == journal.TakeId) ||
            journal.Files.All(f => project.Timeline.Media.Any(m => m.Path == f.Path)))
        {
            RecordingJournal.Delete(directory);
            return null;
        }

        var found = new List<(JournalFile File, MediaInfo Info)>();
        foreach (var file in journal.Files)
        {
            ct.ThrowIfCancellationRequested();
            var path = store.RebasePath(projectId, file.Path);
            if (!File.Exists(path)) continue;
            file.Path = path;
            try
            {
                if (string.Equals(System.IO.Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
                {
                    var wav = WavRepair.Fix(path);
                    if (wav.Duration <= 0.2) continue;
                    found.Add((file, new MediaInfo
                    {
                        Kind = MediaKind.Audio, HasAudio = true, AudioChannels = wav.Channels, SampleRate = wav.SampleRate, Duration = wav.Duration,
                    }));
                }
                else if (probe != null)
                {
                    var info = await probe(path, ct).ConfigureAwait(false);
                    if (info.Duration > 0.2) found.Add((file, info));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FfmpegException) { }
        }
        if (found.Count == 0)
        {
            RecordingJournal.Delete(directory);
            return null;
        }

        // Unbekannte Startzeiten: aus der Länge zurückrechnen (alle Spuren enden etwa gleichzeitig).
        double end = found.Max(f => (f.File.Offset >= 0 ? f.File.Offset : 0) + f.Info.Duration);
        foreach (var (file, info) in found)
        {
            var kind = info.HasVideo ? TrackKind.Video : TrackKind.Audio;
            double offset = file.Offset >= 0 ? file.Offset : Math.Max(0, end - info.Duration);
            var track = project.TrackFor(file.Key, file.Name, kind);
            project.AddMedia(track, file.Path, file.Name, info, journal.TakeBase + offset,
                file.Voice ? file.Name : null, journal.TakeId, file.Voice && journal.VoiceClarity);
        }
        int number = project.Timeline.Markers.Count;
        foreach (var at in journal.Markers.Where(m => m <= end + 1))
            project.Timeline.AddMarker(journal.TakeBase + at, $"Kapitel {++number}");
        var voices = found.Where(f => f.File.Voice).Select(f =>
            new RecordingMicrophone(f.File.Name, f.File.Key.StartsWith("mic:", StringComparison.Ordinal) ? f.File.Key[4..] : f.File.Key,
                f.File.Device ?? f.File.Name, f.Info.Duration)).ToArray();
        project.Recordings.Add(new PodcastRecording(journal.TakeId, end, voices));
        store.Save(project);
        RecordingJournal.Delete(directory);
        return new RecoveredRecording(projectId, project.Name, end, found.Count);
    }
}

public readonly record struct WavInfo(double Duration, int SampleRate, int Channels);

/// <summary>Repariert die Längenangaben einer WAV-Datei, deren Aufnahme nicht sauber beendet wurde.</summary>
public static class WavRepair
{
    public static WavInfo Fix(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        Span<byte> header = stackalloc byte[12];
        if (stream.Read(header) < 12 || Encoding.ASCII.GetString(header[..4]) != "RIFF" || Encoding.ASCII.GetString(header[8..12]) != "WAVE")
            throw new InvalidDataException("Keine WAV-Datei.");
        int rate = 0, channels = 0, blockAlign = 0;
        Span<byte> chunk = stackalloc byte[8];
        while (stream.Position + 8 <= stream.Length)
        {
            long chunkStart = stream.Position;
            stream.ReadExactly(chunk);
            var id = Encoding.ASCII.GetString(chunk[..4]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (id == "fmt ")
            {
                Span<byte> fmt = stackalloc byte[16];
                stream.ReadExactly(fmt);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmt[12..]);
                stream.Position = chunkStart + 8 + size + (size & 1);
                continue;
            }
            if (id == "data")
            {
                if (rate <= 0 || blockAlign <= 0) throw new InvalidDataException("Das WAV-Format fehlt.");
                long dataStart = chunkStart + 8;
                long available = stream.Length - dataStart;
                available -= available % blockAlign;
                available = Math.Min(available, uint.MaxValue - dataStart);
                if (size != available || size == 0)
                {
                    Span<byte> number = stackalloc byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)available);
                    stream.Position = chunkStart + 4;
                    stream.Write(number);
                    BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)(dataStart + available - 8));
                    stream.Position = 4;
                    stream.Write(number);
                    stream.Flush(flushToDisk: true);
                }
                return new WavInfo((double)available / blockAlign / rate, rate, channels);
            }
            if (size == 0 && id.Trim('\0').Length == 0) break;
            stream.Position = chunkStart + 8 + size + (size & 1);
        }
        throw new InvalidDataException("Die WAV-Datei enthält keine Tondaten.");
    }
}
