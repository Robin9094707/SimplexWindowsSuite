using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimplexSuite.Core.Common;

public sealed class AppSettings
{
    public string StudioAccent { get; set; } = "System";
    public string Theme { get; set; } = "System";           // System | Light | Dark
    public string Backdrop { get; set; } = "Mica";          // Mica | MicaAlt | Acrylic | None
    public string? FfmpegPath { get; set; }
    public string WhisperModel { get; set; } = "ggml-base.bin";
    public string WhisperLiveModel { get; set; } = "ggml-base-q5_1.bin";
    public string? WhisperEditorModel { get; set; }
    public string? WhisperCaptionModel { get; set; }
    public string RetakeDenoiseModel { get; set; } = "standard";
    public string? LocalSummaryModel { get; set; }
    public int SummaryHighlights { get; set; } = 8;
    public string WhisperLanguage { get; set; } = "de";
    public int WhisperThreads { get; set; } = Math.Max(1, Environment.ProcessorCount - 1);
    public bool WhisperVerbatim { get; set; } = true;
    /// <summary>Sprechpausen vor der Erkennung herausfiltern (Silero-VAD).</summary>
    public bool WhisperVad { get; set; } = true;
    public int WorkingSampleRate { get; set; } = 48000;
    public bool ForceMono { get; set; }
    public int MaxUndoMegabytes { get; set; } = 1024;
    public string? LastExportFolder { get; set; }
    public List<string> RecentFiles { get; set; } = new();
    public string FillerWords { get; set; } = "äh, ähm, äähm, öh, öhm, hm, hmm, mhm, ehm, uh, um, uhm, erm";
    /// <summary>Optionaler KI-Anbieter für Zusammenfassungen und Namensvorschläge ("off" = keiner).</summary>
    public string AiProvider { get; set; } = "off";
    /// <summary>Beim Podcast-Export Untertitel und Liedtext mitliefern.</summary>
    public bool ExportSubtitles { get; set; } = true;
    /// <summary>Einrichtungsassistent beim ersten Start abgeschlossen.</summary>
    public bool OnboardingDone { get; set; }
    /// <summary>Vom Hardware-Check gemessene Rechenleistung (GFLOPS), 0 = noch nicht gemessen.</summary>
    public double MeasuredGflops { get; set; }
    /// <summary>Sprechererkennung beim Transkribieren vorhandener Dateien.</summary>
    public bool DetectSpeakers { get; set; } = true;
    /// <summary>Gewähltes Modell je Anbieter.</summary>
    public Dictionary<string, string> AiModels { get; set; } = new();
    /// <summary>Nach dem Transkribieren Spuren, Aufnahmen und Kapitel automatisch benennen.</summary>
    public bool AiAutoName { get; set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static AppSettings? _current;
    public static AppSettings Current => _current ??= Load();

    /// <summary>Alle Einstellungen auf Werkszustand (Datenordner und Folgen bleiben unberührt).</summary>
    public static void Reset()
    {
        _current = new AppSettings();
        _current.Save();
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), Options);
                if (s != null) return s;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, Options));
        }
        catch { }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 12) RecentFiles.RemoveRange(12, RecentFiles.Count - 12);
        Save();
    }
}
