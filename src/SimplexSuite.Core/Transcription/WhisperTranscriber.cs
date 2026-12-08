using SimplexSuite.Core.Audio;

namespace SimplexSuite.Core.Transcription;

public sealed class TranscriptionOptions
{
    public string ModelPath { get; set; } = "";
    public string Language { get; set; } = "de";
    public bool Translate { get; set; }
    public int Threads { get; set; } = Math.Max(1, Environment.ProcessorCount - 1);
    /// <summary>Wörtlich: ermutigt Whisper, Füllwörter (äh, ähm) mit zu transkribieren.</summary>
    public bool Verbatim { get; set; } = true;
    public string? Prompt { get; set; }
    /// <summary>Sprechpausen vorab erkennen (Silero-VAD, sonst Pegel) – verhindert erfundenen Text in Stille.</summary>
    public bool UseVad { get; set; } = true;
    public string? VadModelPath { get; set; }
}

/// <summary>Lokale Spracherkennung mit whisper.cpp oder NVIDIA Parakeet – komplett offline.</summary>
public static class WhisperTranscriber
{
    /// <param name="mono16k">16 kHz Mono-Samples</param>
    public static async Task<Transcript> TranscribeAsync(float[] mono16k, TranscriptionOptions opt, IProgress<double>? progress, CancellationToken ct)
    {
        return await Task.Run(async () =>
        {
            await using var session = SpeechSession.Open(opt);
            var transcript = await session.ProcessAsync(mono16k, ct, progress).ConfigureAwait(false);
            transcript.Language = opt.Language;
            return transcript;
        }, ct).ConfigureAwait(false);
    }

    public static string ToSrt(Transcript t, int maxWords = 9)
    {
        var sb = new System.Text.StringBuilder();
        int i = 1;
        foreach (var line in t.BuildLines(maxWords, 0.8))
        {
            sb.AppendLine((i++).ToString());
            sb.Append(Common.TimeFormat.Srt(line.Start)).Append(" --> ").AppendLine(Common.TimeFormat.Srt(line.End));
            sb.AppendLine(line.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string ToVtt(Transcript t, int maxWords = 9)
    {
        var sb = new System.Text.StringBuilder("WEBVTT\n\n");
        foreach (var line in t.BuildLines(maxWords, 0.8))
        {
            sb.Append(Common.TimeFormat.Vtt(line.Start)).Append(" --> ").AppendLine(Common.TimeFormat.Vtt(line.End));
            sb.AppendLine(line.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string ToText(Transcript t, bool timestamps)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var line in t.BuildLines(30, 1.5))
        {
            if (timestamps) sb.Append('[').Append(Common.TimeFormat.Format(line.Start, false)).Append("] ");
            sb.AppendLine(line.Text);
        }
        return sb.ToString();
    }
}
