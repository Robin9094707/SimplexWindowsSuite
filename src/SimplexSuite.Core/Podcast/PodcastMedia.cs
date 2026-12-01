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

    public static async Task<Transcript> TranscribeAsync(string file, double duration, TranscriptionOptions options,
        IProgress<double>? progress, CancellationToken ct)
    {
        // Begrenzte Audio-Batches halten den Arbeitsspeicher auch bei langen Aufnahmen klein.
        const int batchSeconds = 120;
        var result = new Transcript { Language = options.Language };
        await using var model = new SegmentedWhisper(options);
        for (double offset = 0; offset < duration; offset += batchSeconds)
        {
            double length = Math.Min(batchSeconds, duration - offset);
            var wav = AppPaths.NewTempFile(".wav");
            try
            {
                await RunAsync(new[] { "-ss", TimeFormat.Inv(offset), "-i", file, "-t", TimeFormat.Inv(length), "-vn",
                    "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav }, ct);
                var part = await model.ProcessAsync(wav, ct);
                foreach (var word in part.Words)
                {
                    if (word.Start >= length) continue;
                    word.Start += offset;
                    word.End = Math.Min(duration, word.End + offset);
                    result.Words.Add(word);
                }
                progress?.Report(Math.Min(1, (offset + length) / duration));
            }
            finally { TryDelete(wav); }
        }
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
            foreach (var word in media.PodcastTranscript.Words)
            {
                var middle = (word.Start + word.End) / 2;
                if (middle < clip.In || middle >= sourceEnd) continue;
                var copied = word.Clone();
                copied.Start = clip.Start + (Math.Max(clip.In, word.Start) - clip.In) / speed;
                copied.End = clip.Start + (Math.Min(sourceEnd, word.End) - clip.In) / speed;
                transcript.Words.Add(copied);
            }
            lines.AddRange(transcript.BuildLines(media.TranscriptUsesSegments ? 1 : 14).Select(l =>
                new SpeakerLine(l.Start, l.End, clip.SpeakerOverride ?? media.Speaker ?? track.Name, l.Text, track.Id) { Words = l.Words.ToArray(), ClipId = clip.Id, SegmentTiming = media.TranscriptUsesSegments }));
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

public sealed class SegmentedWhisper : IAsyncDisposable
{
    private readonly TranscriptionOptions _options;
    private readonly Whisper.net.WhisperFactory _factory;
    private readonly Whisper.net.WhisperProcessor _processor;

    public SegmentedWhisper(TranscriptionOptions options)
    {
        _options = options;
        _factory = Whisper.net.WhisperFactory.FromPath(options.ModelPath);
        try
        {
            _processor = _factory.CreateBuilder()
                .WithLanguage(options.Language)
                .WithThreads(Math.Clamp(options.Threads, 1, 6))
                .WithTokenTimestamps()
                .SplitOnWord()
                .WithMaxSegmentLength(1)
                .Build();
        }
        catch { _factory.Dispose(); throw; }
    }

    public async Task<Transcript> ProcessAsync(string wav, CancellationToken ct)
    {
        using var stream = File.OpenRead(wav);
        return await ProcessAsync(stream, ct).ConfigureAwait(false);
    }

    public async Task<Transcript> ProcessAsync(Stream stream, CancellationToken ct)
    {
        var transcript = new Transcript { Language = _options.Language };
        await foreach (var segment in _processor.ProcessAsync(stream, ct).ConfigureAwait(false))
        {
            var text = segment.Text.Trim();
            if (text.Length == 0 || (text.StartsWith('[') && text.EndsWith(']'))) continue;
            if (text.Length <= 2 && text.All(char.IsPunctuation) && transcript.Words.Count > 0)
            {
                transcript.Words[^1].Text += text;
                continue;
            }
            transcript.Words.Add(new TranscriptWord
            {
                Text = text, Start = segment.Start.TotalSeconds,
                End = Math.Max(segment.End.TotalSeconds, segment.Start.TotalSeconds + 0.05),
                Probability = segment.Probability,
            });
        }
        return transcript;
    }

    public ValueTask DisposeAsync()
    {
        _processor.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}
