using System.Globalization;
using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

public enum CleanupKind { Pause, Filler }

/// <summary>Ein Bereich der Timeline, der auf allen Spuren entfernt werden kann.</summary>
public sealed record CleanupCut(double Start, double End, CleanupKind Kind, string Label)
{
    public double Length => End - Start;
}

/// <summary>
/// Automatischer Feinschnitt anhand des Transkripts: zu lange Sprechpausen kürzen und Füllwörter (äh, ähm …) entfernen.
/// Geschnitten wird nur dort, wo in diesem Moment niemand sonst spricht, damit keine Wörter anderer Sprecher fehlen.
/// </summary>
public static class PodcastCleanup
{
    /// <summary>Kurze Pausen ab dieser Länge werden auf <paramref name="keep"/> gekürzt.</summary>
    public static IReadOnlyList<CleanupCut> FindPauses(VideoProject timeline, double longerThan = 1.5, double keep = 0.6)
    {
        keep = Math.Max(0.1, keep);
        longerThan = Math.Max(keep + 0.1, longerThan);
        var words = Words(timeline);
        var cuts = new List<CleanupCut>();
        if (words.Count < 2) return cuts;
        // Belegte Zeit aller Sprecher zusammenführen, dann Lücken dazwischen suchen.
        double busyUntil = words[0].End;
        for (int i = 1; i < words.Count; i++)
        {
            var word = words[i];
            double gap = word.Start - busyUntil;
            if (gap > longerThan)
            {
                double start = busyUntil + keep / 2, end = word.Start - keep / 2;
                if (end - start > 0.05) cuts.Add(new CleanupCut(start, end, CleanupKind.Pause, $"Pause {gap.ToString("0.0", CultureInfo.GetCultureInfo("de-DE"))} s"));
            }
            busyUntil = Math.Max(busyUntil, word.End);
        }
        return cuts;
    }

    /// <summary>Füllwörter, die sich ohne hörbaren Bruch entfernen lassen.</summary>
    public static IReadOnlyList<CleanupCut> FindFillers(VideoProject timeline, IEnumerable<string> fillers, bool avoidHarshCuts = true)
    {
        var set = fillers.Select(Normalize).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var words = Words(timeline);
        var cuts = new List<CleanupCut>();
        for (int i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (!word.IsFiller && !set.Contains(Normalize(word.Text))) continue;
            double start = word.Start, end = word.End;
            if (end - start < 0.06 || end - start > 2.5) continue;
            // Spricht in diesem Moment jemand anderes? Dann nicht schneiden.
            bool overlaps = words.Where((other, j) => j != i && other.End > start + 0.02 && other.Start < end - 0.02).Any();
            if (overlaps) continue;
            if (avoidHarshCuts)
            {
                double before = i > 0 ? start - words.Take(i).Max(w => w.End) : 1;
                double after = i + 1 < words.Count ? words[i + 1].Start - end : 1;
                // Hängt das Füllwort direkt an Nachbarwörtern, klingt der Schnitt abgehackt.
                if (before < 0.03 && after < 0.03) continue;
            }
            cuts.Add(new CleanupCut(start, end, CleanupKind.Filler, $"„{word.Text.Trim(' ', ',', '.', '…')}“"));
        }
        return Merge(cuts);
    }

    /// <summary>Schneidet alle Bereiche (von hinten nach vorne, damit die Zeiten gültig bleiben).</summary>
    public static double Apply(PodcastProject project, IEnumerable<CleanupCut> cuts, double fade = 0.02)
    {
        double removed = 0;
        foreach (var cut in Merge(cuts.ToList()).OrderByDescending(c => c.Start))
        {
            double start = Math.Max(0, cut.Start), end = Math.Min(project.Timeline.Duration, cut.End);
            if (end - start < 0.03) continue;
            project.CutRange(start, end, fade);
            removed += end - start;
        }
        return removed;
    }

    private static List<CleanupCut> Merge(List<CleanupCut> cuts)
    {
        var result = new List<CleanupCut>();
        foreach (var cut in cuts.OrderBy(c => c.Start))
        {
            if (result.Count > 0 && cut.Start <= result[^1].End + 0.01)
            {
                var last = result[^1];
                result[^1] = last with { End = Math.Max(last.End, cut.End) };
            }
            else result.Add(cut);
        }
        return result;
    }

    /// <summary>Alle Wörter aller hörbaren Sprachspuren in Timeline-Zeit, sortiert.</summary>
    private static List<TranscriptWord> Words(VideoProject timeline) =>
        PodcastMedia.SpeakerLines(timeline).SelectMany(l => l.Words).Where(w => w.End > w.Start)
            .OrderBy(w => w.Start).ToList();

    private static string Normalize(string text) => text.Trim().Trim(',', '.', '!', '?', '…', ';', ':', '"', '„', '“').ToLowerInvariant();
}
