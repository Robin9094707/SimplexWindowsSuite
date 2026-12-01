using System.Text;
using System.Text.RegularExpressions;

namespace SimplexSuite.Core.Podcast;

public static partial class PodcastSummary
{
    private static readonly HashSet<string> Common = new(
        ("aber alle alles also andere auch auf aus beim bin bis bist dann das dass dem den der des die dir doch du durch ein eine " +
         "einem einen einer eines er es euch für ganz geht gibt habe haben hat hier hin ich ihm ihn ihr im in ist ja kann kein " +
         "mal man mehr mich mir mit muss nach nein nicht noch nun nur oder ohne sein seine selbst sich sie sind so soll schon " +
         "über und uns unter vom von vor war was weil weiter welche wenn wer werden wie wieder wir wo wurde würde zum zur")
        .Split(' '), StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?:\[?\d{1,2}:\d{2}(?::\d{2})?(?:[.,]\d+)?\]?\s*(?:[·–—-]\s*)?)?[^:]{1,90}:\s*")]
    private static partial Regex SpeakerPrefix();

    [GeneratedRegex(@"\p{L}{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex Terms();

    public static string Extract(IEnumerable<string> lines, int highlights)
    {
        var candidates = lines.Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(line => (Line: line, Terms: Terms().Matches(SpeakerPrefix().Replace(line, "", 1)).Select(m => m.Value.ToLowerInvariant())
                .Where(term => !Common.Contains(term)).Distinct().ToArray())).Where(x => x.Terms.Length >= 3).ToArray();
        if (candidates.Length == 0) return "Im Transkript gibt es noch keine ausreichend langen Wortbeiträge.";

        var counts = candidates.SelectMany(x => x.Terms).GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        int sections = Math.Clamp(highlights, 3, 16);
        sections = Math.Min(sections, candidates.Length);
        var output = new StringBuilder("## Wichtige Wortbeiträge\n\n");
        for (int section = 0; section < sections; section++)
        {
            int from = section * candidates.Length / sections;
            int to = (section + 1) * candidates.Length / sections;
            var best = candidates[from..to].MaxBy(x => x.Terms.Sum(term => Math.Log(1 + counts[term])) / Math.Sqrt(x.Terms.Length));
            var safe = best.Line.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("[", "\\[").Replace("]", "\\]");
            output.Append("- ").AppendLine(safe);
        }
        return output.ToString();
    }
}
