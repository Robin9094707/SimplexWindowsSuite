using System.Text.Json;
using System.Text.Json.Serialization;
using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Core.Transcription;

/// <summary>Eine eigenständige Transkription einer vorhandenen Audio- oder Videodatei.</summary>
public sealed class TranscriptDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    /// <summary>Originaldatei (wird nicht kopiert).</summary>
    public string SourcePath { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public double Duration { get; set; }
    public string Language { get; set; } = "de";
    public string Model { get; set; } = "";
    public bool SpeakersDetected { get; set; }
    public Transcript Transcript { get; set; } = new();
    /// <summary>Namen der erkannten Sprecher (Index → Name).</summary>
    public Dictionary<int, string> SpeakerNames { get; set; } = new();
    /// <summary>Folge, falls die Datei zur Weiterbearbeitung in den Schnitt übernommen wurde.</summary>
    public Guid? EpisodeId { get; set; }

    [JsonIgnore] public int SpeakerCount => Transcript.Words.Where(w => w.Speaker != null).Select(w => w.Speaker).Distinct().Count();
    [JsonIgnore] public int WordCount => Transcript.Words.Count;

    public string SpeakerName(int? speaker) =>
        speaker is int s && SpeakerNames.TryGetValue(s, out var name) && !string.IsNullOrWhiteSpace(name) ? name
        : SpeakersDetected ? SpeakerDiarization.DefaultName(speaker) : "";

    public IReadOnlyList<TranscriptEntry> Entries() => TranscriptExport.FromTranscript(Transcript, SpeakerName);

    public IEnumerable<int> Speakers() => Transcript.Words.Where(w => w.Speaker != null).Select(w => w.Speaker!.Value).Distinct().Order();
}

public sealed record TranscriptDocumentInfo(Guid Id, string Title, string SourcePath, DateTimeOffset Created, double Duration, int Speakers, int Words);

/// <summary>Ablage aller eigenständigen Transkriptionen im Datenordner („Transkripte“).</summary>
public sealed class TranscriptLibrary
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly string _root;

    public TranscriptLibrary(string? root = null) => _root = root ?? Path.Combine(DataLocation.Current.PodcastRoot, "Transkripte");
    public string Root => Directory.CreateDirectory(_root).FullName;

    private string FileOf(Guid id) => Path.Combine(Root, id.ToString("N") + ".json");

    public void Save(TranscriptDocument document)
    {
        var path = FileOf(document.Id);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(document, Json));
        File.Move(temp, path, true);
    }

    public TranscriptDocument Load(Guid id) =>
        JsonSerializer.Deserialize<TranscriptDocument>(File.ReadAllText(FileOf(id)), Json) ?? throw new InvalidDataException("Die Transkription ist leer.");

    public IReadOnlyList<TranscriptDocumentInfo> List()
    {
        var list = new List<TranscriptDocumentInfo>();
        foreach (var file in Directory.EnumerateFiles(Root, "*.json"))
        {
            try
            {
                var doc = JsonSerializer.Deserialize<TranscriptDocument>(File.ReadAllText(file), Json);
                if (doc != null) list.Add(new(doc.Id, doc.Title, doc.SourcePath, doc.Created, doc.Duration, doc.SpeakerCount, doc.WordCount));
            }
            catch (JsonException) { }
            catch (IOException) { }
        }
        return list.OrderByDescending(d => d.Created).ToArray();
    }

    public void Delete(Guid id)
    {
        var path = FileOf(id);
        if (File.Exists(path)) File.Delete(path);
    }
}
