using System.Globalization;
using System.Text;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Core.Video;

public sealed class RenderRequest
{
    public double RangeStart { get; set; }
    public double RangeEnd { get; set; } = double.MaxValue;
    public double ScaleFactor { get; set; } = 1;
    public bool IncludeVideo { get; set; } = true;
    public bool IncludeAudio { get; set; } = true;
}

public sealed class RenderGraph
{
    public List<string> InputArgs { get; } = new();
    public string FilterComplex { get; set; } = "";
    public string? VideoLabel { get; set; }
    public string? AudioLabel { get; set; }
    public required string WorkDir { get; init; }
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
}

public sealed class ExportSettings
{
    public string Container { get; set; } = "mp4";      // mp4, mov, mkv, webm, gif, mp3, wav, m4a
    public string VideoCodec { get; set; } = "h264";    // h264, hevc, vp9, av1, prores
    public string Encoder { get; set; } = "cpu";        // cpu, nvenc, qsv, amf
    public int Quality { get; set; } = 20;              // CRF / CQ
    public string Preset { get; set; } = "medium";
    public int AudioBitrateKbps { get; set; } = 192;
    public double ScaleFactor { get; set; } = 1;
    public double RangeStart { get; set; }
    public double RangeEnd { get; set; } = double.MaxValue;

    public bool PodcastLoudness { get; set; }
    public string? Title { get; set; }
    public string? Artist { get; set; }
    /// <summary>Kapitel relativ zum Exportbeginn.</summary>
    public List<(double Time, string Title)> Chapters { get; set; } = new();
    /// <summary>Weitere Tags (FFmpeg-Schlüssel wie album, genre, date, track, comment, copyright).</summary>
    public Dictionary<string, string> Metadata { get; set; } = new();
    /// <summary>Quadratisches JPEG/PNG als Cover für Musikplayer und Podcast-Apps.</summary>
    public string? CoverPath { get; set; }
    /// <summary>SRT-Datei, die als Untertitelspur eingebettet wird (MP4, MOV, M4A, MKV, WebM).</summary>
    public string? SubtitlePath { get; set; }
    public string SubtitleLanguage { get; set; } = "ger";
    /// <summary>Unsynchronisierter Liedtext (MP3-Tag) – für Player, die keine Untertitelspur kennen.</summary>
    public string? Lyrics { get; set; }
    public bool SupportsCover => Container is "mp3" or "m4a" or "mp4" or "mov" or "flac";
    public bool SupportsSubtitles => Container is "mp4" or "mov" or "m4a" or "mkv" or "webm";
    public bool SupportsChapters => Container is "mp3" or "m4a" or "mp4" or "mov" or "mkv" or "flac";
    public bool IsAudioOnly => Container is "mp3" or "wav" or "m4a" or "flac";
}

/// <summary>Übersetzt ein Timeline-Projekt in einen FFmpeg-Filtergraphen.</summary>
public static class RenderGraphBuilder
{
    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);

    public static RenderGraph Build(VideoProject p, RenderRequest r)
    {
        double total = p.Duration;
        double r0 = Math.Max(0, r.RangeStart);
        double r1 = Math.Min(total, r.RangeEnd);
        if (r1 <= r0) r1 = r0 + Math.Max(0.1, 1.0 / p.Fps);
        double T = r1 - r0;
        double s = r.ScaleFactor;
        int W = Even(p.Width * s), H = Even(p.Height * s);
        var g = new RenderGraph { WorkDir = AppPaths.NewTempDir(), Duration = T, Width = W, Height = H, Fps = p.Fps };
        var fc = new List<string>();
        var audioLabels = new List<string>();
        int input = 0;
        string baseLabel = "b0";
        int baseIdx = 0;
        var fontCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (r.IncludeVideo)
            fc.Add($"color=c={Ffmpeg.Hex(p.Background)}:s={W}x{H}:r={F(p.Fps)}:d={F(T)},format=yuv420p[b0]");

        // Unterste Spur zuerst zeichnen
        for (int ti = p.Tracks.Count - 1; ti >= 0; ti--)
        {
            var track = p.Tracks[ti];
            foreach (var clip in track.Clips.OrderBy(c => c.Start))
            {
                double cs = clip.Start, ce = clip.End;
                if (ce <= r0 || cs >= r1) continue;
                double o = Math.Max(0, r0 - cs);
                double sStart = Math.Max(cs, r0) - r0;
                double dur = Math.Min(ce, r1) - Math.Max(cs, r0);
                if (dur <= 0.001) continue;

                if (track.Kind == TrackKind.Text)
                {
                    if (!r.IncludeVideo || track.Hidden || string.IsNullOrWhiteSpace(clip.Text)) continue;
                    string next = "b" + (++baseIdx);
                    fc.Add($"[{baseLabel}]{DrawText(clip, g, s, sStart, sStart + dur, o, fontCache, baseIdx)}[{next}]");
                    baseLabel = next;
                    continue;
                }

                var media = p.FindMedia(clip.MediaId);
                if (media == null) continue;
                string path = clip.UseIsolation && media.IsolatedPath is { } isolated && File.Exists(isolated)
                    ? isolated : media.Path;
                if (!File.Exists(path)) continue;
                bool visual = r.IncludeVideo && track.Kind == TrackKind.Video && !track.Hidden && media.Kind != MediaKind.Audio;
                bool audible = r.IncludeAudio && !track.Muted && !clip.MuteAudio && media.HasAudio && media.Kind != MediaKind.Image;
                if (!visual && !audible) continue;

                double speed = media.Kind == MediaKind.Image ? 1 : Math.Clamp(clip.Speed, 0.1, 16);
                if (media.Kind == MediaKind.Image)
                {
                    g.InputArgs.AddRange(new[] { "-loop", "1", "-framerate", F(p.Fps), "-t", F(dur + 0.1), "-i", path });
                }
                else
                {
                    g.InputArgs.AddRange(new[] { "-ss", F(clip.In + o * speed), "-t", F(dur * speed + 0.05), "-i", path });
                }
                int k = input++;

                if (visual)
                {
                    string vl = "v" + k;
                    fc.Add($"[{k}:v]{VideoChain(p, clip, media, s, speed, o, dur, sStart)}[{vl}]");
                    string next = "b" + (++baseIdx);
                    string ox = F(clip.PosX * s), oy = F(clip.PosY * s);
                    fc.Add($"[{baseLabel}][{vl}]overlay=x='(W-w)/2+{ox}':y='(H-h)/2+{oy}':eof_action=pass:enable='between(t,{F(sStart)},{F(sStart + dur)})'[{next}]");
                    baseLabel = next;
                }
                if (audible)
                {
                    string al = "a" + k;
                    string processed = sStart > 0.00001 ? $"ac{k}" : al;
                    fc.Add($"[{k}:a]{AudioChain(clip, track, speed, o, dur)}[{processed}]");
                    if (sStart > 0.00001)
                    {
                        // Silence is generated on demand. A long offset does not allocate an equally long delay buffer.
                        fc.Add($"anullsrc=r=48000:cl=stereo,atrim=0:{F(sStart)},asetpts=PTS-STARTPTS[ap{k}]");
                        fc.Add($"[ap{k}][{processed}]concat=n=2:v=0:a=1[{al}]");
                    }
                    audioLabels.Add(al);
                }
            }
        }

        if (r.IncludeVideo)
        {
            if (p.PodcastKaraoke && PodcastCaptions.WriteAss(Path.Combine(g.WorkDir, "podcast.ass"), p, r0, r1))
                fc.Add($"[{baseLabel}]ass=podcast.ass,format=yuv420p[vout]");
            else fc.Add($"[{baseLabel}]format=yuv420p[vout]");
            g.VideoLabel = "vout";
        }
        if (r.IncludeAudio)
        {
            fc.Add($"anullsrc=r=48000:cl=stereo,atrim=0:{F(T)}[asil]");
            if (audioLabels.Count == 0) fc.Add("[asil]anull[aout]");
            else fc.Add("[asil]" + string.Concat(audioLabels.Select(a => $"[{a}]")) +
                        $"amix=inputs={audioLabels.Count + 1}:duration=first:dropout_transition=0:normalize=0,atrim=0:{F(T)}[aout]");
            g.AudioLabel = "aout";
        }
        g.FilterComplex = string.Join(";", fc);
        return g;
    }

    private static string VideoChain(VideoProject p, Clip c, MediaItem m, double s, double speed, double o, double dur, double sStart)
    {
        var f = new List<string>();
        f.Add(m.Kind == MediaKind.Image ? "setpts=PTS-STARTPTS" : $"setpts=(PTS-STARTPTS)/{F(speed)}");
        f.Add($"fps={F(p.Fps)}");
        double cl = Math.Clamp(c.CropLeft, 0, 0.45), cr = Math.Clamp(c.CropRight, 0, 0.45);
        double ct = Math.Clamp(c.CropTop, 0, 0.45), cb = Math.Clamp(c.CropBottom, 0, 0.45);
        if (cl + cr + ct + cb > 0.0001)
            f.Add($"crop=iw*{F(1 - cl - cr)}:ih*{F(1 - ct - cb)}:iw*{F(cl)}:ih*{F(ct)}");
        double srcW = Math.Max(2, (m.Width > 0 ? m.Width : p.Width) * (1 - cl - cr));
        double srcH = Math.Max(2, (m.Height > 0 ? m.Height : p.Height) * (1 - ct - cb));
        double W = p.Width * s, H = p.Height * s;
        double fit = c.Fill ? Math.Max(W / srcW, H / srcH) : Math.Min(W / srcW, H / srcH);
        double sc = Math.Clamp(c.Scale, 0.01, 20);
        f.Add($"scale={Even(srcW * fit * sc)}:{Even(srcH * fit * sc)}:flags=bicubic");
        f.Add("setsar=1");
        if (c.FlipH) f.Add("hflip");
        if (c.FlipV) f.Add("vflip");
        if (Math.Abs(c.Brightness) > 1e-4 || Math.Abs(c.Contrast - 1) > 1e-4 || Math.Abs(c.Saturation - 1) > 1e-4 || Math.Abs(c.Gamma - 1) > 1e-4)
            f.Add($"eq=brightness={F(c.Brightness)}:contrast={F(c.Contrast)}:saturation={F(c.Saturation)}:gamma={F(c.Gamma)}");
        if (Math.Abs(c.Hue) > 1e-4) f.Add($"hue=h={F(c.Hue)}");
        if (Math.Abs(c.Temperature) > 1e-4)
        {
            double t = Math.Clamp(c.Temperature, -1, 1) * 0.3;
            f.Add($"colorbalance=rm={F(t)}:bm={F(-t)}:rh={F(t * 0.5)}:bh={F(-t * 0.5)}");
        }
        if (c.Blur > 0.01) f.Add($"gblur=sigma={F(c.Blur * s)}");
        if (c.Sharpen > 0.01) f.Add($"unsharp=5:5:{F(Math.Clamp(c.Sharpen, 0, 3))}:5:5:0");
        if (c.Vignette > 0.01) f.Add($"vignette=a={F(0.1 + Math.Clamp(c.Vignette, 0, 1) * 1.2)}");
        if (c.ChromaKey)
            f.Add($"chromakey=color={Ffmpeg.Hex(c.ChromaColor)}:similarity={F(Math.Clamp(c.ChromaSimilarity, 0.01, 1))}:blend={F(Math.Clamp(c.ChromaBlend, 0, 1))}");
        f.Add("format=yuva420p");
        if (c.Opacity < 0.999) f.Add($"colorchannelmixer=aa={F(Math.Clamp(c.Opacity, 0, 1))}");
        if (c.FadeIn > o + 0.001)
            f.Add($"fade=t=in:st=0:d={F(c.FadeIn - o)}:alpha=1");
        if (c.FadeOut > 0.001)
        {
            double st = c.Duration - c.FadeOut - o;
            if (st < dur) f.Add($"fade=t=out:st={F(Math.Max(0, st))}:d={F(c.FadeOut)}:alpha=1");
        }
        if (Math.Abs(c.Rotation) > 0.01)
        {
            string rad = F(c.Rotation * Math.PI / 180);
            f.Add($"rotate={rad}:c=none:ow=rotw({rad}):oh=roth({rad})");
        }
        f.Add($"setpts=PTS+{F(sStart)}/TB");
        return string.Join(",", f);
    }

    private static string AudioChain(Clip c, Track t, double speed, double o, double dur)
    {
        var f = new List<string> { "asetpts=PTS-STARTPTS" };
        if (Math.Abs(speed - 1) > 1e-4)
        {
            double x = speed;
            while (x > 2.0) { f.Add("atempo=2.0"); x /= 2.0; }
            while (x < 0.5) { f.Add("atempo=0.5"); x /= 0.5; }
            f.Add("atempo=" + F(x));
        }
        f.Add("aformat=sample_rates=48000:channel_layouts=stereo");
        f.Add($"atrim=0:{F(dur)}");
        if (c.Denoise || c.VoiceClarity) f.Add(c.Denoise ? "afftdn=nr=18:nf=-40:tn=1" : "afftdn=nr=8:nf=-42:tn=1");
        if (c.VoiceClarity)
        {
            f.Add("highpass=f=75");
            f.Add("equalizer=f=320:t=o:w=1:g=-2");
            f.Add("equalizer=f=3200:t=o:w=1:g=2.5");
            f.Add("acompressor=threshold=0.16:ratio=2.5:attack=10:release=100:makeup=1.25");
        }
        var preset = c.SoundPreset switch
        {
            "radio" => "highpass=f=420,lowpass=f=3100,acompressor=threshold=0.11:ratio=3:attack=8:release=65",
            "warm" => "equalizer=f=145:t=o:w=1.5:g=4,lowpass=f=10000",
            "soft" => "highpass=f=95,lowpass=f=4100",
            _ => null,
        };
        if (preset != null) f.Add(preset);
        double vol = Math.Max(0, c.Volume * t.Volume);
        if (c.EndVolume is double endVolume && Math.Abs(endVolume - c.Volume) > 1e-4 && c.Duration > 0.001)
        {
            // Gleichmäßiger Lautstärkeverlauf über den ganzen Clip (auch bei Vorschau ab der Mitte).
            double last = Math.Max(0, endVolume * t.Volume);
            f.Add($"volume='{F(vol)}+({F(last - vol)})*min(1,max(0,(t+{F(o)})/{F(c.Duration)}))':eval=frame");
        }
        else if (Math.Abs(vol - 1) > 1e-4) f.Add($"volume={F(vol)}");
        if (c.AudioFadeIn > o + 0.0001)
        {
            long length = Math.Max(1, (long)Math.Round(c.AudioFadeIn * 48000));
            long offset = (long)Math.Round(o * 48000);
            // Shift the fade's time base instead of restarting it when previewing from the middle.
            f.Add($"asetpts=PTS+{offset}/48000/TB");
            f.Add($"afade=t=in:ns={length}:curve=qsin");
            f.Add("asetpts=PTS-STARTPTS");
        }
        if (c.AudioFadeOut > 0.001)
        {
            double st = c.Duration - c.AudioFadeOut - o;
            if (st < dur)
            {
                double offset = Math.Max(0, -st);
                if (offset > 0) f.Add($"asetpts=PTS+{F(offset)}/TB");
                f.Add($"afade=t=out:st={F(Math.Max(0, st))}:d={F(c.AudioFadeOut)}:curve=qsin");
                if (offset > 0) f.Add("asetpts=PTS-STARTPTS");
            }
        }
        return string.Join(",", f);
    }

    private static string DrawText(Clip c, RenderGraph g, double s, double a, double b, double o, Dictionary<string, string> fontCache, int idx)
    {
        var textFile = $"t{idx}.txt";
        var text = c.Text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        File.WriteAllText(Path.Combine(g.WorkDir, textFile), text, new UTF8Encoding(false));
        var opts = new List<string> { $"textfile={textFile}", "expansion=none" };
        var font = FontCatalog.Find(c.FontFamily, c.Bold, c.Italic) ?? FontCatalog.Default;
        if (font != null)
        {
            if (!fontCache.TryGetValue(font.FilePath, out var local))
            {
                local = $"font{fontCache.Count}{Path.GetExtension(font.FilePath).ToLowerInvariant()}";
                try { File.Copy(font.FilePath, Path.Combine(g.WorkDir, local), true); fontCache[font.FilePath] = local; }
                catch { local = ""; }
            }
            if (local.Length > 0) opts.Add($"fontfile={local}");
        }
        opts.Add($"fontsize={F(Math.Max(4, c.FontSize * s))}");
        opts.Add($"fontcolor={Ffmpeg.Hex(c.FontColor)}");
        if (c.LineSpacing != 0) opts.Add($"line_spacing={F(c.LineSpacing * s)}");
        opts.Add($"x='w*{F(c.TextX)}-text_w/2'");
        opts.Add($"y='h*{F(c.TextY)}-text_h/2'");
        if (c.OutlineWidth > 0.01)
        {
            opts.Add($"borderw={F(Math.Max(1, c.OutlineWidth * s))}");
            opts.Add($"bordercolor={Ffmpeg.Hex(c.OutlineColor)}");
        }
        if (c.ShadowOffset > 0.01)
        {
            opts.Add($"shadowx={F(c.ShadowOffset * s)}");
            opts.Add($"shadowy={F(c.ShadowOffset * s)}");
            opts.Add("shadowcolor=0x000000@0.6");
        }
        if (c.Box)
        {
            opts.Add("box=1");
            opts.Add($"boxcolor={Ffmpeg.Hex(c.BoxColor)}@{F(Math.Clamp(c.BoxOpacity, 0, 1))}");
            opts.Add($"boxborderw={F(Math.Max(0, c.BoxPadding * s))}");
        }
        // Deckkraft inkl. Ein-/Ausblendung als Ausdruck
        var terms = new List<string>();
        if (c.FadeIn > 0.001) terms.Add($"(t-{F(a - o)})/{F(c.FadeIn)}");
        if (c.FadeOut > 0.001) terms.Add($"({F(a - o + c.Duration)}-t)/{F(c.FadeOut)}");
        string alpha = terms.Count switch
        {
            0 => F(Math.Clamp(c.Opacity, 0, 1)),
            1 => $"{F(Math.Clamp(c.Opacity, 0, 1))}*clip({terms[0]},0,1)",
            _ => $"{F(Math.Clamp(c.Opacity, 0, 1))}*clip(min({terms[0]},{terms[1]}),0,1)",
        };
        opts.Add($"alpha='{alpha}'");
        opts.Add($"enable='between(t,{F(a)},{F(b)})'");
        return "drawtext=" + string.Join(":", opts);
    }

    // ------------------------------------------------------------------ Ausgabe-Argumente

    public static List<string> ExportArgs(RenderGraph g, ExportSettings e, string output)
    {
        var a = new List<string> { "-y", "-filter_complex_threads", "2" };
        a.AddRange(g.InputArgs);
        int chapterInput = -1;
        if (e.Chapters.Count > 0 && e.SupportsChapters)
        {
            var meta = Path.Combine(g.WorkDir, "chapters.txt");
            File.WriteAllText(meta, Audio.AudioIO.BuildFfMetadata(e.Chapters, g.Duration), new System.Text.UTF8Encoding(false));
            chapterInput = g.InputArgs.Count(arg => arg == "-i");
            a.AddRange(new[] { "-f", "ffmetadata", "-i", meta });
        }
        int coverInput = -1;
        if (e.SupportsCover && !string.IsNullOrEmpty(e.CoverPath) && File.Exists(e.CoverPath))
        {
            coverInput = a.Count(arg => arg == "-i");
            a.AddRange(new[] { "-i", e.CoverPath });
        }
        int subtitleInput = -1;
        if (e.SupportsSubtitles && !string.IsNullOrEmpty(e.SubtitlePath) && File.Exists(e.SubtitlePath))
        {
            subtitleInput = a.Count(arg => arg == "-i");
            a.AddRange(new[] { "-i", e.SubtitlePath });
        }
        string fcx = g.FilterComplex;
        string? vLabel = g.VideoLabel;
        if (e.Container == "gif" && vLabel != null)
        {
            fcx += $";[{vLabel}]fps={F(Math.Min(g.Fps, 20))},split[g1][g2];[g1]palettegen=stats_mode=diff[pal];[g2][pal]paletteuse=dither=sierra2_4a[gif]";
            vLabel = "gif";
        }
        var audioLabel = g.AudioLabel;
        if (e.Container != "gif" && audioLabel != null)
        {
            fcx += e.PodcastLoudness
                ? $";[{audioLabel}]loudnorm=I=-16:LRA=11:TP=-1.5,aresample=48000[master]"
                : $";[{audioLabel}]alimiter=limit=0.97:level=false:latency=true[master]";
            audioLabel = "master";
        }
        a.Add("-filter_complex");
        a.Add(fcx);
        if (!e.IsAudioOnly && vLabel != null) { a.Add("-map"); a.Add($"[{vLabel}]"); }
        if (e.Container != "gif" && audioLabel != null) { a.Add("-map"); a.Add($"[{audioLabel}]"); }
        if (chapterInput >= 0) a.AddRange(new[] { "-map_chapters", chapterInput.ToString(CultureInfo.InvariantCulture) });
        int coverStream = -1;
        if (coverInput >= 0)
        {
            coverStream = !e.IsAudioOnly && vLabel != null ? 1 : 0;
            a.AddRange(new[] { "-map", coverInput.ToString(CultureInfo.InvariantCulture) + ":v:0" });
        }
        if (subtitleInput >= 0)
        {
            a.AddRange(new[] { "-map", subtitleInput.ToString(CultureInfo.InvariantCulture) + ":s:0",
                "-c:s", e.Container switch { "mkv" => "srt", "webm" => "webvtt", _ => "mov_text" },
                "-metadata:s:s:0", "language=" + e.SubtitleLanguage, "-metadata:s:s:0", "title=Transkript",
                "-disposition:s:0", "0" });
        }

        switch (e.Container)
        {
            case "mp3": a.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", e.AudioBitrateKbps + "k", "-id3v2_version", "3" }); break;
            case "wav": a.AddRange(new[] { "-c:a", "pcm_s24le", "-rf64", "auto" }); break;
            case "flac": a.AddRange(new[] { "-c:a", "flac", "-sample_fmt", "s32" }); break;
            case "m4a": a.AddRange(new[] { "-c:a", "aac", "-b:a", e.AudioBitrateKbps + "k" }); break;
            case "gif": a.AddRange(new[] { "-loop", "0" }); break;
            default:
                a.AddRange(VideoCodecArgs(e));
                if (e.Container == "webm") a.AddRange(new[] { "-c:a", "libopus", "-b:a", e.AudioBitrateKbps + "k" });
                else if (e.VideoCodec == "prores") a.AddRange(new[] { "-c:a", "pcm_s16le" });
                else a.AddRange(new[] { "-c:a", "aac", "-b:a", e.AudioBitrateKbps + "k" });
                if (e.Container is "mp4" or "mov") a.AddRange(new[] { "-movflags", "+faststart" });
                break;
        }
        if (coverStream >= 0)
        {
            string s = coverStream.ToString(CultureInfo.InvariantCulture);
            a.AddRange(new[] { $"-c:v:{s}", "copy", $"-disposition:v:{s}", "attached_pic",
                $"-metadata:s:v:{s}", "title=Album cover", $"-metadata:s:v:{s}", "comment=Cover (front)" });
        }
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(e.Title)) tags["title"] = e.Title;
        if (!string.IsNullOrWhiteSpace(e.Artist)) tags["artist"] = e.Artist;
        foreach (var (key, value) in e.Metadata)
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value)) tags[key.Trim()] = value.Trim();
        if (e.Container == "mp3" && !string.IsNullOrWhiteSpace(e.Lyrics))
            a.AddRange(new[] { "-metadata", "lyrics=" + e.Lyrics.Replace("\r", "") });
        foreach (var (key, value) in tags)
            a.AddRange(new[] { "-metadata", $"{key}={value.Replace("\r", "").Replace("\n", e.Container == "mp3" ? " " : "\n")}" });
        a.AddRange(new[] { "-t", F(g.Duration), output });
        return a;
    }

    private static IEnumerable<string> VideoCodecArgs(ExportSettings e)
    {
        string q = e.Quality.ToString(CultureInfo.InvariantCulture);
        switch (e.VideoCodec)
        {
            case "prores":
                return new[] { "-c:v", "prores_ks", "-profile:v", "3", "-pix_fmt", "yuv422p10le" };
            case "vp9":
                return new[] { "-c:v", "libvpx-vp9", "-crf", q, "-b:v", "0", "-row-mt", "1", "-deadline", "good", "-cpu-used", "2", "-pix_fmt", "yuv420p" };
            case "av1":
                return e.Encoder switch
                {
                    "nvenc" => new[] { "-c:v", "av1_nvenc", "-preset", "p5", "-cq", q, "-pix_fmt", "yuv420p" },
                    "qsv" => new[] { "-c:v", "av1_qsv", "-global_quality", q, "-pix_fmt", "nv12" },
                    "amf" => new[] { "-c:v", "av1_amf", "-quality", "quality", "-rc", "cqp", "-qp_i", q, "-qp_p", q },
                    _ => new[] { "-c:v", "libsvtav1", "-crf", q, "-preset", "8", "-pix_fmt", "yuv420p" },
                };
            case "hevc":
                return e.Encoder switch
                {
                    "nvenc" => new[] { "-c:v", "hevc_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", q, "-b:v", "0", "-tag:v", "hvc1", "-pix_fmt", "yuv420p" },
                    "qsv" => new[] { "-c:v", "hevc_qsv", "-global_quality", q, "-tag:v", "hvc1", "-pix_fmt", "nv12" },
                    "amf" => new[] { "-c:v", "hevc_amf", "-quality", "quality", "-rc", "cqp", "-qp_i", q, "-qp_p", q, "-tag:v", "hvc1" },
                    _ => new[] { "-c:v", "libx265", "-preset", e.Preset, "-crf", q, "-tag:v", "hvc1", "-pix_fmt", "yuv420p" },
                };
            default:
                return e.Encoder switch
                {
                    "nvenc" => new[] { "-c:v", "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", q, "-b:v", "0", "-pix_fmt", "yuv420p" },
                    "qsv" => new[] { "-c:v", "h264_qsv", "-global_quality", q, "-pix_fmt", "nv12" },
                    "amf" => new[] { "-c:v", "h264_amf", "-quality", "quality", "-rc", "cqp", "-qp_i", q, "-qp_p", q },
                    _ => new[] { "-c:v", "libx264", "-preset", e.Preset, "-crf", q, "-pix_fmt", "yuv420p", "-profile:v", "high" },
                };
        }
    }

    public static List<string> FrameArgs(RenderGraph g, string outputJpg)
    {
        var a = new List<string> { "-hide_banner", "-v", "error", "-y", "-filter_complex_threads", "2" };
        a.AddRange(g.InputArgs);
        a.AddRange(new[] { "-filter_complex", g.FilterComplex, "-map", $"[{g.VideoLabel}]", "-frames:v", "1", "-q:v", "3", outputJpg });
        return a;
    }

    public static List<string> AudioArgs(RenderGraph g, string outputWav, int sampleRate, int channels)
    {
        var a = new List<string> { "-y", "-filter_complex_threads", "2" };
        a.AddRange(g.InputArgs);
        a.AddRange(new[] { "-filter_complex", g.FilterComplex, "-map", $"[{g.AudioLabel}]",
            "-ac", channels.ToString(), "-ar", sampleRate.ToString(), "-c:a", "pcm_s16le", "-t", F(g.Duration), outputWav });
        return a;
    }

    public static List<string> PreviewArgs(RenderGraph g, string outputMp4)
    {
        var a = new List<string> { "-y", "-filter_complex_threads", "2" };
        a.AddRange(g.InputArgs);
        a.AddRange(new[] { "-filter_complex", g.FilterComplex, "-map", $"[{g.VideoLabel}]", "-map", $"[{g.AudioLabel}]",
            "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "28", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", "-t", F(g.Duration), outputMp4 });
        return a;
    }

    // ------------------------------------------------------------------ Komfort

    public static async Task<string?> RenderFrameAsync(VideoProject p, double t, double scale, CancellationToken ct)
    {
        if (p.Duration <= 0) return null;
        var g = Build(p, new RenderRequest { RangeStart = Math.Min(t, Math.Max(0, p.Duration - 0.05)), RangeEnd = t + 1, ScaleFactor = scale, IncludeAudio = false });
        var output = Path.Combine(g.WorkDir, "frame.jpg");
        var res = await Ffmpeg.RunAsync(FrameArgs(g, output), ct, g.WorkDir).ConfigureAwait(false);
        if (res.ExitCode != 0) throw new FfmpegException("Vorschau fehlgeschlagen:\n" + Ffmpeg.Tail(res.StdErr, 1200));
        return File.Exists(output) ? output : null;
    }

    public static async Task ExportAsync(VideoProject p, ExportSettings e, string output, IProgress<double>? progress, CancellationToken ct)
    {
        double start = Math.Max(0, e.RangeStart);
        double end = Math.Min(p.Duration, e.RangeEnd);
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,
            $".podcast-{Guid.NewGuid():N}{Path.GetExtension(output)}");
        try
        {
            if (ClipCount(p, start, end) > 48)
                await ExportInBatchesAsync(p, e, temporary, start, end, progress, ct).ConfigureAwait(false);
            else
            {
                var graph = Build(p, ExportRequest(e, start, end));
                try { await RunRenderAsync(ExportArgs(graph, e, temporary), graph, progress, ct).ConfigureAwait(false); }
                finally { DeleteDirectory(graph.WorkDir); }
            }
            File.Move(temporary, output, true);
        }
        finally { try { File.Delete(temporary); } catch (IOException) { } }
    }

    private static RenderRequest ExportRequest(ExportSettings settings, double start, double end) => new()
    {
        RangeStart = start, RangeEnd = end, ScaleFactor = settings.ScaleFactor,
        IncludeVideo = !settings.IsAudioOnly, IncludeAudio = settings.Container != "gif",
    };

    private static int ClipCount(VideoProject project, double start, double end) =>
        project.Tracks.Where(t => t.Kind != TrackKind.Text)
            .Sum(t => t.Clips.Count(c => c.Start < end && c.End > start));

    private static async Task ExportInBatchesAsync(VideoProject project, ExportSettings settings, string output,
        double start, double end, IProgress<double>? progress, CancellationToken ct)
    {
        var folder = AppPaths.NewTempDir();
        try
        {
            var list = new List<string> { "ffconcat version 1.0" };
            RenderGraph? sample = null;
            double cursor = start;
            while (cursor < end - 0.00001)
            {
                double next = Math.Min(cursor + 120, end);
                double fps = Math.Max(1, project.Fps);
                while (ClipCount(project, cursor, next) > 48 && next - cursor > 0.5)
                {
                    double midpoint = (next - cursor) / 2;
                    double aligned = Math.Floor(midpoint * fps) / fps;
                    next = cursor + (aligned > 0 ? aligned : midpoint);
                }
                if (ClipCount(project, cursor, next) > 96)
                    throw new InvalidOperationException("Zu viele gleichzeitig überlappende Clips. Verteile sie auf der Timeline.");
                var graph = Build(project, ExportRequest(settings, cursor, next));
                sample ??= graph;
                var file = $"part-{list.Count:0000}.mkv";
                var args = new List<string> { "-y", "-filter_complex_threads", "2" };
                args.AddRange(graph.InputArgs);
                args.AddRange(new[] { "-filter_complex", graph.FilterComplex });
                if (graph.VideoLabel != null)
                    args.AddRange(new[] { "-map", $"[{graph.VideoLabel}]", "-c:v", "ffv1", "-threads", "2" });
                if (graph.AudioLabel != null)
                    args.AddRange(new[] { "-map", $"[{graph.AudioLabel}]", "-c:a", "pcm_s24le" });
                args.AddRange(new[] { "-t", F(graph.Duration), Path.Combine(folder, file) });
                try { await RunRenderAsync(args, graph, null, ct).ConfigureAwait(false); }
                finally { DeleteDirectory(graph.WorkDir); }
                list.Add("file " + file);
                list.Add("duration " + F(next - cursor));
                cursor = next;
                progress?.Report(0.75 * (cursor - start) / (end - start));
            }

            var format = sample ?? throw new InvalidOperationException("Die Timeline ist leer.");
            var playlist = Path.Combine(folder, "episode.ffconcat");
            File.WriteAllLines(playlist, list, new UTF8Encoding(false));
            var final = new RenderGraph
            {
                WorkDir = folder, Duration = end - start, Width = format.Width, Height = format.Height, Fps = format.Fps,
                VideoLabel = format.VideoLabel, AudioLabel = format.AudioLabel,
                FilterComplex = string.Join(";", new[]
                {
                    format.VideoLabel == null ? null : $"[0:v]null[{format.VideoLabel}]",
                    format.AudioLabel == null ? null : $"[0:a]anull[{format.AudioLabel}]",
                }.Where(line => line != null)),
            };
            final.InputArgs.AddRange(new[] { "-f", "concat", "-safe", "1", "-i", playlist });
            var finalProgress = progress == null ? null : new Progress<double>(value => progress.Report(0.75 + 0.25 * value));
            await RunRenderAsync(ExportArgs(final, settings, output), final, finalProgress, ct).ConfigureAwait(false);
            progress?.Report(1);
        }
        finally { DeleteDirectory(folder); }
    }

    private static void DeleteDirectory(string path)
    {
        try { Directory.Delete(path, true); } catch (IOException) { }
    }

    public static async Task<string> RenderPreviewAsync(VideoProject p, double from, double length, double scale, IProgress<double>? progress, CancellationToken ct, bool audioOnly = false)
    {
        bool video = !audioOnly && (p.PodcastKaraoke || p.Tracks.Any(t => t.Kind != TrackKind.Audio && !t.Hidden && t.Clips.Count > 0));
        var g = Build(p, new RenderRequest { RangeStart = from, RangeEnd = from + length, ScaleFactor = scale, IncludeVideo = video });
        var output = Path.Combine(g.WorkDir, video ? "preview.mp4" : "preview.wav");
        try
        {
            var args = video ? PreviewArgs(g, output) : AudioArgs(g, output, 48000, 2);
            await RunRenderAsync(args, g, progress, ct).ConfigureAwait(false);
            return output;
        }
        catch
        {
            try { Directory.Delete(g.WorkDir, true); } catch (IOException) { }
            throw;
        }
    }

    private static async Task RunRenderAsync(List<string> args, RenderGraph graph, IProgress<double>? progress, CancellationToken ct)
    {
        int index = args.IndexOf("-filter_complex");
        if (index >= 0 && args.Sum(arg => arg.Length + 3) > 22000)
        {
            var script = Path.Combine(graph.WorkDir, "graph.txt");
            File.WriteAllText(script, args[index + 1], new UTF8Encoding(false));
            args[index] = "-/filter_complex";
            args[index + 1] = script;
            try
            {
                await Ffmpeg.RunWithProgressAsync(args, graph.Duration, progress, ct, graph.WorkDir).ConfigureAwait(false);
                return;
            }
            catch (FfmpegException ex) when (ex.Message.Contains("Unrecognized option '/filter_complex'", StringComparison.Ordinal))
            {
                // Older FFmpeg builds use the dedicated script switch.
                args[index] = "-filter_complex_script";
            }
        }
        await Ffmpeg.RunWithProgressAsync(args, graph.Duration, progress, ct, graph.WorkDir).ConfigureAwait(false);
    }

    public static async Task<string> RenderAudioAsync(VideoProject p, int sampleRate, int channels, IProgress<double>? progress, CancellationToken ct)
    {
        var g = Build(p, new RenderRequest { IncludeVideo = false });
        var output = Path.Combine(g.WorkDir, "audio.wav");
        await Ffmpeg.RunWithProgressAsync(AudioArgs(g, output, sampleRate, channels), g.Duration, progress, ct, g.WorkDir).ConfigureAwait(false);
        return output;
    }
}
