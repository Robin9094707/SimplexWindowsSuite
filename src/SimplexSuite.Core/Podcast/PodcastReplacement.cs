using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

public static class PodcastReplacement
{
    public static async Task PrepareAsync(string input, string output, double target, CancellationToken ct, bool matchTone = false, string? reference = null,
        double referenceStart = 0, double referenceLength = 0)
    {
        if (target < 0.075 || target > 45) throw new ArgumentOutOfRangeException(nameof(target));
        // Leave small natural breaths intact, while removing leading and trailing recording silence.
        var trim = output + ".trim.wav";
        try
        {
            await PodcastMedia.RunAsync(new[] { "-i", input, "-af",
                "silenceremove=start_periods=1:start_duration=0.025:start_threshold=-48dB:start_silence=0.018,areverse,silenceremove=start_periods=1:start_duration=0.03:start_threshold=-48dB:start_silence=0.018,areverse",
                "-ar", "48000", "-ac", "1", trim }, ct);
            var info = await MediaProbe.ProbeAsync(trim, ct);
            if (info.Duration < 0.055) throw new InvalidDataException("In der Aufnahme ist keine ausreichend lange Stimme hörbar.");
            var ratio = info.Duration / target;
            if (ratio is < 0.45 or > 2.2)
                throw new InvalidDataException("Die neue Aufnahme hat eine sehr andere Länge. Sprich das Wort etwas passender ein oder markiere den ganzen Satz.");
            var filters = new List<string>();
            if (matchTone)
            {
                filters.AddRange(new[] { "highpass=f=65", "afftdn=nr=7:nf=-43", "acompressor=threshold=0.22:ratio=1.7:attack=10:release=90" });
                if (reference != null && File.Exists(reference) && referenceLength > 0)
                {
                    var originalLevel = await LevelAsync(reference, referenceStart, referenceLength, ct);
                    var newLevel = await LevelAsync(trim, 0, info.Duration, ct);
                    if (originalLevel is double originalDb && newLevel is double correctionDb)
                        filters.Add($"volume={TimeFormat.Inv(Math.Clamp(originalDb - correctionDb, -5, 5))}dB");
                }
            }
            if (ratio is < 0.5 or > 2) { double factor = Math.Sqrt(ratio); filters.Add($"atempo={TimeFormat.Inv(factor)}"); ratio = factor; }
            filters.Add($"atempo={TimeFormat.Inv(ratio)}");
            filters.Add("apad");
            await PodcastMedia.RunAsync(new[] { "-i", trim, "-af", string.Join(",", filters),
                "-t", TimeFormat.Inv(target), "-c:a", "pcm_s16le", output }, ct);
        }
        finally { File.Delete(trim); }
    }

    private static async Task<double?> LevelAsync(string path, double from, double length, CancellationToken ct)
    {
        var result = await Ffmpeg.RunAsync(new[] { "-hide_banner", "-nostats", "-ss", TimeFormat.Inv(from), "-i", path,
            "-t", TimeFormat.Inv(length), "-vn", "-af", "volumedetect", "-f", "null", "-" }, ct);
        var match = System.Text.RegularExpressions.Regex.Match(result.StdErr, @"mean_volume: (-?[0-9.]+) dB");
        if (result.ExitCode == 0 && double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value)) return value;
        return null;
    }

    public static Clip Apply(PodcastProject project, Guid clipId, double from, double to,
        string path, string replacementText, string speaker)
    {
        var found = project.Timeline.FindClip(clipId) ?? throw new InvalidOperationException("Der Clip wurde nicht gefunden.");
        var (track, original) = found;
        var source = project.Timeline.FindMedia(original.MediaId);
        if (track.Locked || source?.HasAudio != true || from < original.Start - 0.001 || to > original.End + 0.001 || to - from < 0.075)
            throw new InvalidOperationException("Wähle mindestens 75 ms innerhalb eines entsperrten Audioclips.");
        from = Math.Max(from, original.Start);
        to = Math.Min(to, original.End);
        var duration = to - from;
        double fade = Math.Min(0.018, duration / 5);
        // Keep the picture and every other track at their original timestamps.
        var replacementTrack = track.Kind == TrackKind.Video
            ? project.TrackFor($"corrections:{track.Id:N}", $"{track.Name} · Korrekturen", TrackKind.Audio)
            : track;
        if (replacementTrack != track) replacementTrack.Volume = track.Volume;
        var newClip = project.AddMedia(replacementTrack, path, replacementText, new MediaInfo
            { Duration = duration, Kind = MediaKind.Audio, HasAudio = true }, from, speaker, voice: original.VoiceClarity);
        var newMedia = project.Timeline.FindMedia(newClip.MediaId)!;
        newClip.Name = replacementText;
        newClip.Duration = duration;
        newClip.Volume = original.Volume;
        newClip.Denoise = original.Denoise;
        newClip.AudioFadeIn = newClip.AudioFadeOut = fade;
        newMedia.TranscriptUsesSegments = true;
        newMedia.PodcastTranscript = new Transcript { Words = new() { new() { Start = 0, End = duration, Text = replacementText } } };

        double start = original.Start, end = original.End;
        var right = original.CloneWithNewId();
        right.Start = to;
        right.In += (to - start) * original.Speed;
        right.Duration = end - to;
        right.AudioFadeIn = Math.Min(fade, right.Duration / 3);
        right.FadeIn = 0;
        if (from - start > 0.001)
        {
            original.Duration = from - start;
            original.AudioFadeOut = Math.Min(fade, original.Duration / 3);
            original.FadeOut = 0;
        }
        else track.Clips.Remove(original);
        if (end - to > 0.001) track.Clips.Add(right);
        if (track.Kind == TrackKind.Video)
        {
            var silentPicture = original.CloneWithNewId();
            silentPicture.Start = from;
            silentPicture.In = right.In - duration * original.Speed;
            silentPicture.Duration = duration;
            silentPicture.FadeIn = silentPicture.FadeOut = 0;
            silentPicture.MuteAudio = true;
            track.Clips.Add(silentPicture);
        }
        track.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
        return newClip;
    }
}
