using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Core.Transcription;

/// <summary>Zwischenstand einer Datei-Transkription.</summary>
public sealed record FileTranscriptionStatus(string Stage, double Fraction, double DoneSeconds, double TotalSeconds);

/// <summary>
/// Transkribiert eine beliebige vorhandene Audio- oder Videodatei lokal (FFmpeg liest jedes gängige Format)
/// und erkennt auf Wunsch, wer wann spricht.
/// </summary>
public static class FileTranscription
{
    public static readonly string[] Extensions =
    {
        ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wma", ".aiff", ".aif", ".amr", ".mka",
        ".mp4", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".3gp", ".flv",
    };

    /// <param name="speakers">null = automatisch, 0 = keine Sprechererkennung, sonst feste Anzahl.</param>
    public static async Task<TranscriptDocument> RunAsync(string path, TranscriptionOptions options, string modelName, int? speakers,
        IProgress<FileTranscriptionStatus>? progress, Action<TranscriptionPiece>? onText, CancellationToken ct)
    {
        var info = await MediaProbe.ProbeAsync(path, ct).ConfigureAwait(false);
        if (!info.HasAudio || info.Duration <= 0) throw new InvalidDataException("Die Datei enthält keine hörbare Tonspur.");
        double total = info.Duration;
        bool diarize = speakers != 0 && SpeakerDiarization.IsInstalled;
        double share = diarize ? 0.82 : 1;

        var speech = new Progress<double>(f => progress?.Report(new FileTranscriptionStatus("Sprache wird erkannt", f * share, f * total, total)));
        var transcript = await PodcastMedia.TranscribeAsync(path, total, options, speech, ct, null, null, onText).ConfigureAwait(false);

        if (diarize && transcript.Words.Count > 0)
        {
            progress?.Report(new FileTranscriptionStatus("Stimmen werden unterschieden", share, total, total));
            var samples = await AudioIO.DecodeAsync(path, SpeechSession.Rate, 1, ct).ConfigureAwait(false);
            var turns = await SpeakerDiarization.RunAsync(samples, speakers, options.Threads,
                new Progress<double>(f => progress?.Report(new FileTranscriptionStatus("Stimmen werden unterschieden", share + (1 - share) * f, total, total))),
                ct).ConfigureAwait(false);
            SpeakerDiarization.AssignSpeakers(transcript.Words, turns);
        }
        progress?.Report(new FileTranscriptionStatus("Fertig", 1, total, total));
        return new TranscriptDocument
        {
            Title = Path.GetFileNameWithoutExtension(path),
            SourcePath = path,
            Duration = total,
            Language = options.Language,
            Model = modelName,
            SpeakersDetected = diarize && transcript.Words.Any(w => w.Speaker != null),
            Transcript = transcript,
        };
    }
}
