using System.Globalization;
using System.Text;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

public static class PodcastCaptions
{
    public static bool WriteAss(string path, VideoProject project, double from, double to)
    {
        var captions = PodcastMedia.SpeakerLines(project).Where(line => line.End > from && line.Start < to).ToArray();
        if (captions.Length == 0) return false;
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("""
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 1280
            PlayResY: 720
            WrapStyle: 0

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Podcast,Arial,40,&H00FFFFFF,&H0000DDFF,&H00101010,&H80000000,-1,0,0,0,100,100,0,0,1,3,1,2,70,70,55,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            """);
        foreach (var line in captions)
        {
            double cursor = line.Start;
            var words = line.Words.Select(w => Plain(w.Text)).ToArray();
            for (int i = 0; i < words.Length; i++)
            {
                double start = Math.Max(cursor, line.Words[i].Start);
                double end = Math.Min(line.Words[i].End, i + 1 < words.Length ? line.Words[i + 1].Start : line.End);
                Print(cursor, start, -1);
                Print(start, end, i);
                cursor = Math.Max(start, end);
            }
            Print(cursor, line.End, -1);

            void Print(double start, double end, int active)
            {
                long lo = (long)Math.Round((Math.Max(start, from) - from) * 100);
                long hi = (long)Math.Round((Math.Min(end, to) - from) * 100);
                if (hi <= lo) return;
                var text = string.Join(" ", words.Select((word, i) => i == active ? @"{\c&H44E1FF&}" + word + @"{\r}" : word));
                writer.WriteLine($"Dialogue: 0,{AssTime(lo)},{AssTime(hi)},Podcast,,0,0,0,,{text}");
            }
        }
        return true;
    }

    private static string Plain(string text) => text.Replace('\\', '／').Replace('{', '(').Replace('}', ')')
        .Replace('\n', ' ').Replace('\r', ' ');

    private static string AssTime(long centiseconds) => string.Create(CultureInfo.InvariantCulture,
        $"{centiseconds / 360000}:{centiseconds / 6000 % 60:00}:{centiseconds / 100 % 60:00}.{centiseconds % 100:00}");
}
