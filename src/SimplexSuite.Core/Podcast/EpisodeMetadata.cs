using System.Globalization;
using System.Text.Json.Serialization;

namespace SimplexSuite.Core.Podcast;

/// <summary>
/// Angaben, die beim Export als MP3-Tags (ID3) bzw. MP4/M4A-Metadaten in die Datei geschrieben werden.
/// Musikplayer, Podcast-Apps und Hosting-Dienste zeigen sie mit dem Cover an.
/// </summary>
public sealed class EpisodeMetadata
{
    /// <summary>Titel der Folge (leer = Projektname).</summary>
    public string Title { get; set; } = "";
    /// <summary>Sprecher / Interpret.</summary>
    public string Artist { get; set; } = "";
    /// <summary>Name des Podcasts (Album).</summary>
    public string Show { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Genre { get; set; } = "Podcast";
    public string Year { get; set; } = "";
    public int? Season { get; set; }
    public int? Episode { get; set; }
    public string Description { get; set; } = "";
    public string Copyright { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Language { get; set; } = "de";
    public string Website { get; set; } = "";
    /// <summary>Quadratisches Coverbild (absoluter Pfad oder Dateiname im Projektordner).</summary>
    public string? CoverPath { get; set; }

    [JsonIgnore] public bool IsEmpty => string.IsNullOrWhiteSpace(Title) && string.IsNullOrWhiteSpace(Show) && string.IsNullOrWhiteSpace(Artist)
        && string.IsNullOrWhiteSpace(Description) && CoverPath == null && Episode == null;

    public EpisodeMetadata Clone() => (EpisodeMetadata)MemberwiseClone();

    /// <summary>Übernimmt Sendungsangaben (Podcastname, Cover, Genre …) aus der Studio-Vorlage, wo die Folge nichts eingetragen hat.</summary>
    public EpisodeMetadata WithDefaults(EpisodeMetadata? show)
    {
        var result = Clone();
        if (show == null) return result;
        if (string.IsNullOrWhiteSpace(result.Show)) result.Show = show.Show;
        if (string.IsNullOrWhiteSpace(result.Artist)) result.Artist = show.Artist;
        if (string.IsNullOrWhiteSpace(result.AlbumArtist)) result.AlbumArtist = show.AlbumArtist;
        if (string.IsNullOrWhiteSpace(result.Genre) || result.Genre == "Podcast") result.Genre = string.IsNullOrWhiteSpace(show.Genre) ? "Podcast" : show.Genre;
        if (string.IsNullOrWhiteSpace(result.Copyright)) result.Copyright = show.Copyright;
        if (string.IsNullOrWhiteSpace(result.Publisher)) result.Publisher = show.Publisher;
        if (string.IsNullOrWhiteSpace(result.Website)) result.Website = show.Website;
        if (string.IsNullOrWhiteSpace(result.Language)) result.Language = show.Language;
        result.CoverPath ??= show.CoverPath;
        return result;
    }

    /// <summary>FFmpeg-Metadaten für den jeweiligen Container.</summary>
    public Dictionary<string, string> ToTags(string container, string fallbackTitle)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Put(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) tags[key] = value.Trim();
        }
        bool mp4 = container is "mp4" or "m4a" or "mov";
        Put("title", string.IsNullOrWhiteSpace(Title) ? fallbackTitle : Title);
        Put("artist", Artist);
        Put("album", Show);
        Put("album_artist", string.IsNullOrWhiteSpace(AlbumArtist) ? Artist : AlbumArtist);
        Put("genre", Genre);
        Put("date", string.IsNullOrWhiteSpace(Year) ? DateTime.Now.Year.ToString(CultureInfo.InvariantCulture) : Year);
        Put("copyright", Copyright);
        Put("publisher", Publisher);
        Put("language", Language);
        if (Episode is { } episode)
        {
            Put("track", episode.ToString(CultureInfo.InvariantCulture));
            if (mp4)
            {
                Put("episode_sort", episode.ToString(CultureInfo.InvariantCulture));
                Put("episode_id", Season is { } s ? $"S{s:00}E{episode:00}" : $"Folge {episode}");
            }
        }
        if (Season is { } season)
        {
            Put("disc", season.ToString(CultureInfo.InvariantCulture));
            if (mp4) Put("season_number", season.ToString(CultureInfo.InvariantCulture));
        }
        if (mp4)
        {
            Put("show", Show);
            Put("description", Description);
            Put("synopsis", Description);
            Put("comment", Website);
        }
        else
        {
            var comment = string.Join(" · ", new[] { Description, Website }.Where(v => !string.IsNullOrWhiteSpace(v)));
            Put("comment", comment);
        }
        return tags;
    }
}
