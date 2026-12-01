using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

public static class PodcastReplacement
{
    private const int Rate = 48000;
    public const double MinimumSeconds = 0.049;

    public static async Task PrepareAsync(string input, string output, double target, CancellationToken ct,
        bool matchTone = false, string? reference = null, double referenceStart = 0, double referenceLength = 0,
        string? denoiseModel = null)
    {
        if (!double.IsFinite(target) || target < MinimumSeconds || target > 45) throw new ArgumentOutOfRangeException(nameof(target));
        int frames = (int)Math.Round(target * Rate);
        var work = AppPaths.NewTempDir();
        var trim = Path.Combine(work, "trim.wav");
        var stretch = Path.Combine(work, "stretch.wav");
        var original = Path.Combine(work, "original.wav");
        try
        {
            const string silence = "silenceremove=start_periods=1:start_duration=0.014:start_threshold=-48dB:start_silence=0.009";
            var filters = new List<string> { "aformat=sample_rates=48000:channel_layouts=mono" };
            if (matchTone && denoiseModel != null)
            {
                File.Copy(denoiseModel, Path.Combine(work, "voice.rnnn"));
                // 10 ms frames and a dry component retain short consonants at the word boundaries.
                filters.Add("apad=pad_dur=0.02");
                filters.Add("arnndn=m=voice.rnnn:mix=0.55");
            }
            filters.AddRange(new[] { silence, "areverse", silence, "areverse" });
            await RunInAsync(work, new[] { "-i", input, "-vn", "-af", string.Join(",", filters), trim }, ct);
            var voice = await AudioIO.DecodeAsync(trim, Rate, 1, ct);
            double ratio = voice.Length / (double)frames;
            if (voice.Length < Rate * 0.029 || ratio < 0.36 || ratio > 2.2)
                throw new InvalidDataException("Die Stimme passt nicht in die markierte Zeit. Sprich beim Startsignal oder wähle einen längeren Abschnitt.");

            if (Math.Abs(ratio - 1) > 0.015)
            {
                var fit = Tempo(ratio);
                await RunInAsync(work, new[] { "-i", trim, "-af", fit, stretch }, ct);
                voice = await AudioIO.DecodeAsync(stretch, Rate, 1, ct);
            }
            Array.Resize(ref voice, frames);
            if (reference != null && File.Exists(reference) && referenceLength > 0)
            {
                await RunInAsync(work, new[] { "-ss", TimeFormat.Inv(referenceStart), "-t", TimeFormat.Inv(referenceLength),
                    "-i", reference, "-vn", "-af", Tempo(referenceLength / target),
                    "-ar", Rate.ToString(), "-ac", "1", original }, ct);
                var edge = await AudioIO.DecodeAsync(original, Rate, 1, ct);
                Array.Resize(ref edge, frames);
                Blend(voice, edge, matchTone);
            }
            await using var file = File.Create(output);
            AudioIO.WriteWav16(file, voice, Rate, 1);
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    private static string Tempo(double factor)
    {
        if (Math.Abs(factor - 1) < 0.0001) return "anull";
        var stages = new List<string>();
        while (factor < 0.5) { stages.Add("atempo=0.5"); factor *= 2; }
        while (factor > 2) { stages.Add("atempo=2.0"); factor /= 2; }
        stages.Add("atempo=" + TimeFormat.Inv(factor));
        return string.Join(",", stages);
    }

    private static async Task RunInAsync(string work, IEnumerable<string> args, CancellationToken ct)
    {
        var result = await Ffmpeg.RunAsync(new[] { "-hide_banner", "-v", "error", "-y" }.Concat(args), ct, work);
        if (result.ExitCode != 0) throw new FfmpegException(Ffmpeg.Tail(result.StdErr, 900));
    }

    private static void Blend(float[] voice, float[] original, bool matchTone)
    {
        double oldRms = SpeechLevel(original), newRms = SpeechLevel(voice);
        if (matchTone && oldRms > 0.002 && newRms > 0.002)
        {
            double gain = Math.Clamp(oldRms / newRms, 0.5, 2);
            for (int i = 0; i < voice.Length; i++) voice[i] = (float)Math.Clamp(voice[i] * gain, -0.98, 0.98);
        }
        int edge = Math.Min(Rate * 9 / 1000, voice.Length / 8);
        for (int i = 0; i < edge; i++)
        {
            float weight = (float)(0.5 - 0.5 * Math.Cos(Math.PI * i / edge));
            int end = voice.Length - 1 - i;
            voice[i] = original[i] * (1 - weight) + voice[i] * weight;
            voice[end] = original[end] * (1 - weight) + voice[end] * weight;
        }
    }

    private static double SpeechLevel(float[] samples)
    {
        const int block = Rate / 50;
        var levels = new List<double>();
        for (int i = 0; i < samples.Length; i += block)
        {
            int length = Math.Min(block, samples.Length - i);
            double sum = 0;
            for (int j = 0; j < length; j++) sum += samples[i + j] * samples[i + j];
            levels.Add(Math.Sqrt(sum / length));
        }
        levels.Sort();
        return levels[levels.Count * 3 / 4];
    }

    public static Clip Apply(PodcastProject project, Guid clipId, double from, double to,
        string path, string replacementText, string speaker, bool preparedEdges = false)
    {
        var found = project.Timeline.FindClip(clipId) ?? throw new InvalidOperationException("Der Clip wurde nicht gefunden.");
        var (track, original) = found;
        var source = project.Timeline.FindMedia(original.MediaId);
        if (track.Locked || source?.HasAudio != true || from < original.Start - 0.001 || to > original.End + 0.001 || to - from < MinimumSeconds)
            throw new InvalidOperationException("Wähle mindestens 50 ms innerhalb eines entsperrten Audioclips.");
        from = Math.Max(from, original.Start);
        to = Math.Min(to, original.End);
        var duration = to - from;
        double fade = preparedEdges ? 0 : Math.Min(0.018, duration / 5);
        // Keep the picture and every other track at their original timestamps.
        var replacementTrack = track.Kind == TrackKind.Video
            ? project.TrackFor($"corrections:{track.Id:N}", $"{track.Name} · Korrekturen", TrackKind.Audio)
            : track;
        if (replacementTrack != track)
        {
            replacementTrack.Volume = track.Volume;
            replacementTrack.Muted = track.Muted;
        }
        var newClip = project.AddMedia(replacementTrack, path, replacementText, new MediaInfo
            { Duration = duration, Kind = MediaKind.Audio, HasAudio = true }, from, speaker, voice: original.VoiceClarity);
        var newMedia = project.Timeline.FindMedia(newClip.MediaId)!;
        newClip.Name = replacementText;
        newClip.Duration = duration;
        newClip.Volume = original.Volume;
        newClip.Denoise = original.Denoise;
        newClip.SoundPreset = original.SoundPreset;
        newClip.AudioFadeIn = newClip.AudioFadeOut = fade;
        newMedia.TranscriptUsesSegments = replacementText.Trim().Any(char.IsWhiteSpace);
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
