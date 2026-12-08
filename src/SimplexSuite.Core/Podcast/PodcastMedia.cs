using System.Text.Json;
using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

public static class PodcastMedia
{
    public static async Task<VideoProject> ImportAsync(PodcastProjects store, Guid project, string path, double start,
        bool includeVideo, CancellationToken ct)
    {
        var info = await MediaProbe.ProbeAsync(path, ct);
        if (info.Duration <= 0 || (!info.HasAudio && !(includeVideo && info.HasVideo)))
            throw new InvalidDataException("Die Datei enthält keine nutzbare Podcast-Spur.");
        var imported = new PodcastProject();
        var outputs = new List<string>();
        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var probe = await Ffmpeg.RunToolAsync(Ffmpeg.FfprobePath,
                new[] { "-v", "error", "-show_streams", "-of", "json", path }, ct);
            if (probe.ExitCode != 0) throw new FfmpegException(Ffmpeg.Tail(probe.StdErr, 1200));
            using var doc = JsonDocument.Parse(probe.StdOut);
            int i = 0;
            foreach (var stream in doc.RootElement.GetProperty("streams").EnumerateArray())
            {
                if (stream.GetProperty("codec_type").GetString() != "audio") continue;
                int index = stream.GetProperty("index").GetInt32();
                var wav = store.NewMedia(project, ".wav");
                outputs.Add(wav);
                await RunAsync(new[] { "-i", path, "-map", $"0:{index}", "-vn", "-af",
                    "aresample=48000:async=1:first_pts=0", "-ar", "48000", "-ac", "2",
                    "-c:a", "pcm_s24le", "-rf64", "auto", wav }, ct);
                var audio = await MediaProbe.ProbeAsync(wav, ct);
                string label = stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("title", out var title)
                    ? title.GetString() ?? $"Spur {i + 1}" : $"Spur {i + 1}";
                ++i;
                var track = imported.TrackFor($"obs:{i}", $"Import · {i}", TrackKind.Audio);
                imported.AddMedia(track, wav, $"{name} · {label}", audio, start, label);
            }
            if (includeVideo && info.HasVideo)
            {
                var video = store.NewMedia(project, ".mkv");
                outputs.Add(video);
                await RunAsync(new[] { "-i", path, "-map", "0:V:0", "-an", "-c:v", "copy", video }, ct);
                var visual = await MediaProbe.ProbeAsync(video, ct);
                var track = imported.TrackFor("obs:video", "Import · Video", TrackKind.Video);
                imported.AddMedia(track, video, name, visual, start);
            }
            return imported.Timeline;
        }
        catch
        {
            foreach (var output in outputs) TryDelete(output);
            throw;
        }
    }

    public static async Task<float[]> PeaksAsync(string path, CancellationToken ct = default)
    {
        const int rate = 8000, blocksPerSecond = 50;
        using var process = new System.Diagnostics.Process
        {
            StartInfo = Ffmpeg.CreateStartInfo(Ffmpeg.FfmpegPath,
                new[] { "-v", "error", "-i", path, "-vn", "-ac", "1", "-ar", rate.ToString(), "-f", "s16le", "pipe:1" }),
        };
        process.Start();
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync(ct);
        using var stop = ct.Register(() => Ffmpeg.TryKill(process));
        var input = process.StandardOutput.BaseStream;
        var buffer = new byte[rate * 2];
        var peaks = new List<float>();
        while (true)
        {
            int count = await input.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
            if (count < 2) break;
            for (int offset = 0; offset + 1 < count; offset += rate * 2 / blocksPerSecond)
            {
                int peak = 0;
                for (int pos = offset; pos + 1 < Math.Min(count, offset + rate * 2 / blocksPerSecond); pos += 2)
                    peak = Math.Max(peak, Math.Abs((int)System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(pos, 2))));
                peaks.Add(peak / 32768f);
            }
        }
        await process.WaitForExitAsync(ct);
        var detail = await errors;
        if (process.ExitCode != 0) throw new FfmpegException(Ffmpeg.Tail(detail, 1200));
        return peaks.ToArray();
    }

    public static Task<Transcript> TranscribeAsync(string file, double duration, TranscriptionOptions options,
        IProgress<double>? progress, CancellationToken ct) => TranscribeAsync(file, duration, options, progress, ct, null, null, null);

    /// <param name="resume">Zwischenstand einer abgebrochenen Transkription (z. B. nach einem Absturz).</param>
    /// <param name="checkpoint">Wird nach jedem fertigen Block mit dem bisherigen Ergebnis aufgerufen.</param>
    /// <param name="onText">Liefert jeden gerade erkannten Satzabschnitt für die Live-Anzeige.</param>
    public static async Task<Transcript> TranscribeAsync(string file, double duration, TranscriptionOptions options,
        IProgress<double>? progress, CancellationToken ct, TranscriptionCheckpoint? resume,
        Action<TranscriptionCheckpoint>? checkpoint, Action<TranscriptionPiece>? onText)
    {
        // Begrenzte Audio-Blöcke halten den Arbeitsspeicher auch bei langen Aufnahmen klein;
        // die Blockgrenzen liegen in Sprechpausen.
        await using var model = SpeechSession.Open(options);
        var result = await model.ProcessLongAsync(async (offset, length, token) =>
        {
            var wav = AppPaths.NewTempFile(".wav");
            try
            {
                await RunAsync(new[] { "-ss", TimeFormat.Inv(offset), "-i", file, "-t", TimeFormat.Inv(length), "-vn",
                    "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav }, token);
                await using var stream = File.OpenRead(wav);
                return SpeechSession.ReadWav16k(stream);
            }
            finally { TryDelete(wav); }
        }, duration, progress, ct, resume: resume, checkpoint: checkpoint, onText: onText);
        result.Language = options.Language;
        return result;
    }

    public static IReadOnlyList<SpeakerLine> SpeakerLines(VideoProject timeline)
    {
        var lines = new List<SpeakerLine>();
        foreach (var track in timeline.Tracks.Where(t => !t.Muted && t.Kind != TrackKind.Text))
        foreach (var clip in track.Clips.Where(c => !c.MuteAudio))
        {
            var media = timeline.FindMedia(clip.MediaId);
            if (media?.PodcastTranscript == null) continue;
            var transcript = new Transcript();
            var speed = Math.Clamp(clip.Speed, 0.1, 16);
            double sourceEnd = clip.In + clip.Duration * speed;
            string fallback = clip.SpeakerOverride ?? media.Speaker ?? track.Name;
            int? runSpeaker = null;
            void Flush()
            {
                if (transcript.Words.Count == 0) return;
                // Erkannte Sprecher (mehrere Personen auf einer Spur) behalten ihren eigenen Namen.
                string name = clip.SpeakerOverride == null && runSpeaker is int s && media.SpeakerNames != null
                    ? media.SpeakerNames.TryGetValue(s, out var known) && !string.IsNullOrWhiteSpace(known) ? known : $"Sprecher {s + 1}"
                    : fallback;
                lines.AddRange(transcript.BuildLines(media.TranscriptUsesSegments ? 1 : 14).Select(l =>
                    new SpeakerLine(l.Start, l.End, name, l.Text, track.Id) { Words = l.Words.ToArray(), ClipId = clip.Id, SegmentTiming = media.TranscriptUsesSegments }));
                transcript = new Transcript();
            }
            foreach (var word in media.PodcastTranscript.Words)
            {
                var middle = (word.Start + word.End) / 2;
                if (middle < clip.In || middle >= sourceEnd) continue;
                if (media.SpeakerNames != null && word.Speaker != runSpeaker) { Flush(); runSpeaker = word.Speaker; }
                var copied = word.Clone();
                copied.Start = clip.Start + (Math.Max(clip.In, word.Start) - clip.In) / speed;
                copied.End = clip.Start + (Math.Min(sourceEnd, word.End) - clip.In) / speed;
                transcript.Words.Add(copied);
            }
            Flush();
        }
        return lines.OrderBy(l => l.Start).ThenBy(l => l.Speaker, StringComparer.CurrentCulture).ToArray();
    }

    public static async Task RunAsync(IEnumerable<string> args, CancellationToken ct)
    {
        var result = await Ffmpeg.RunAsync(new[] { "-hide_banner", "-v", "error", "-y" }.Concat(args), ct);
        if (result.ExitCode != 0) throw new FfmpegException(Ffmpeg.Tail(result.StdErr, 1800));
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
    }
}

public sealed record SpeakerLine(double Start, double End, string Speaker, string Text, Guid TrackId)
{
    public Guid ClipId { get; init; }
    public bool SegmentTiming { get; init; }
    public IReadOnlyList<TranscriptWord> Words { get; init; } = Array.Empty<TranscriptWord>();
    public string Display => $"[{TimeFormat.Format(Start, false)}] {Speaker}: {Text}";
}
