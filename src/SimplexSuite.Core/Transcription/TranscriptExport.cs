using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SimplexSuite.Core.Audio;

namespace SimplexSuite.Core.Transcription;

/// <summary>Ein gesprochener Abschnitt (meist ein Satz) mit Sprecher.</summary>
public sealed record TranscriptEntry(double Start, double End, string Speaker, string Text)
{
    public IReadOnlyList<TranscriptWord> Words { get; init; } = Array.Empty<TranscriptWord>();
}

/// <summary>Aufbau eines Text-Exports.</summary>
public enum TranscriptLayout
{
    /// <summary>Durchgehender Text in Absätzen – ohne Namen und Zeiten (Rohtext).</summary>
    Plain,
    /// <summary>Wortprotokoll: je Wortbeitrag ein Absatz mit Sprecher und optional Zeit.</summary>
    Protocol,
    /// <summary>Je Satz eine Zeile mit Zeitstempel (und Sprecher).</summary>
    Lines,
}

public enum TranscriptFormat { Text, Markdown, Word, Srt, WebVtt, Lrc, PodcastJson }

public sealed class TranscriptExportOptions
{
    public TranscriptLayout Layout { get; set; } = TranscriptLayout.Protocol;
    public bool Speakers { get; set; } = true;
    public bool Timestamps { get; set; } = true;
    public bool Header { get; set; } = true;
    public string? Title { get; set; }
    /// <summary>Zusätzliche Kopfzeilen, z. B. Datum, Länge, Teilnehmende.</summary>
    public List<string> HeaderLines { get; set; } = new();
    /// <summary>Untertitel: höchstens so viele Wörter je Einblendung.</summary>
    public int CaptionWords { get; set; } = 10;
    /// <summary>Untertitel: höchstens so lange je Einblendung.</summary>
    public double CaptionSeconds { get; set; } = 6;
    /// <summary>Untertitel: Sprechername voranstellen („Anna: …“).</summary>
    public bool CaptionSpeakers { get; set; }

    public static TranscriptExportOptions Raw() => new() { Layout = TranscriptLayout.Plain, Speakers = false, Timestamps = false, Header = false };
}

/// <summary>Ein Absatz der Textausgabe.</summary>
public sealed record TranscriptParagraph(double Start, double End, string Speaker, string Text);

/// <summary>
/// Exportiert Transkripte als Text, Markdown, Word, Untertitel (SRT, WebVTT), Liedtext (LRC) oder Podcasting-2.0-JSON.
/// </summary>
public static class TranscriptExport
{
    public static readonly IReadOnlyList<(TranscriptFormat Format, string Name, string Extension)> Formats = new[]
    {
        (TranscriptFormat.Word, "Word-Dokument", ".docx"),
        (TranscriptFormat.Text, "Textdatei", ".txt"),
        (TranscriptFormat.Markdown, "Markdown", ".md"),
        (TranscriptFormat.Srt, "Untertitel SRT", ".srt"),
        (TranscriptFormat.WebVtt, "Untertitel WebVTT", ".vtt"),
        (TranscriptFormat.Lrc, "Liedtext LRC (Musikplayer)", ".lrc"),
        (TranscriptFormat.PodcastJson, "Podcasting 2.0 JSON", ".json"),
    };

    public static string Extension(TranscriptFormat format) => Formats.First(f => f.Format == format).Extension;
    public static bool IsCaption(TranscriptFormat format) => format is TranscriptFormat.Srt or TranscriptFormat.WebVtt or TranscriptFormat.Lrc or TranscriptFormat.PodcastJson;

    // ------------------------------------------------------------------ Aufbereitung

    /// <summary>Teilt ein Transkript in Sätze; Sprecher kommen aus <see cref="TranscriptWord.Speaker"/> oder dem Standardnamen.</summary>
    public static IReadOnlyList<TranscriptEntry> FromTranscript(Transcript transcript, Func<int?, string> speakerName)
    {
        var entries = new List<TranscriptEntry>();
        var current = new List<TranscriptWord>();
        int? speaker = null;
        foreach (var word in transcript.Words.Where(w => !string.IsNullOrWhiteSpace(w.Text)).OrderBy(w => w.Start))
        {
            bool split = current.Count > 0 && (word.Speaker != speaker || word.Start - current[^1].End > 1.6 ||
                (current.Count >= 3 && EndsSentence(current[^1].Text)) || current.Count >= 40);
            if (split) Flush();
            if (current.Count == 0) speaker = word.Speaker;
            current.Add(word);
        }
        Flush();
        return entries;

        void Flush()
        {
            if (current.Count == 0) return;
            entries.Add(new TranscriptEntry(current[0].Start, current[^1].End, speakerName(speaker), Join(current)) { Words = current.ToArray() });
            current = new List<TranscriptWord>();
        }
    }

    public static string Join(IEnumerable<TranscriptWord> words)
    {
        var sb = new StringBuilder();
        foreach (var word in words)
        {
            var text = word.Text.Trim();
            if (text.Length == 0) continue;
            bool glue = sb.Length == 0 || (text.Length > 0 && text.All(ch => char.IsPunctuation(ch)) && text[0] is ',' or '.' or '!' or '?' or ';' or ':' or ')' or '…');
            if (!glue) sb.Append(' ');
            sb.Append(text);
        }
        return sb.ToString();
    }

    private static bool EndsSentence(string text) => text.EndsWith('.') || text.EndsWith('?') || text.EndsWith('!') || text.EndsWith('…');

    /// <summary>Fasst Sätze zu Absätzen zusammen: Sprecherwechsel, längere Pausen oder sehr lange Absätze beginnen neu.</summary>
    public static IReadOnlyList<TranscriptParagraph> Paragraphs(IEnumerable<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        var result = new List<TranscriptParagraph>();
        if (options.Layout == TranscriptLayout.Lines)
            return entries.Where(e => e.Text.Trim().Length > 0).Select(e => new TranscriptParagraph(e.Start, e.End, e.Speaker, e.Text.Trim())).ToArray();
        double maxGap = options.Layout == TranscriptLayout.Plain ? 2.5 : 6;
        TranscriptParagraph? open = null;
        int words = 0;
        foreach (var entry in entries.OrderBy(e => e.Start))
        {
            var text = entry.Text.Trim();
            if (text.Length == 0) continue;
            int count = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            bool sameSpeaker = open != null && open.Speaker == entry.Speaker;
            bool join = open != null && sameSpeaker && entry.Start - open.End <= maxGap && words + count <= 220;
            if (join)
            {
                open = open! with { End = Math.Max(open.End, entry.End), Text = open.Text + " " + text };
                result[^1] = open;
                words += count;
            }
            else
            {
                open = new TranscriptParagraph(entry.Start, entry.End, entry.Speaker, text);
                result.Add(open);
                words = count;
            }
        }
        return result;
    }

    public static string Time(double seconds, bool hours)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        return hours ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
    }

    private static bool NeedsHours(IEnumerable<TranscriptEntry> entries) => entries.Any(e => e.End >= 3600);

    // ------------------------------------------------------------------ Text & Markdown

    public static string ToText(IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        bool hours = NeedsHours(entries);
        var sb = new StringBuilder();
        if (options.Header && !string.IsNullOrWhiteSpace(options.Title))
        {
            sb.AppendLine(options.Title.Trim());
            foreach (var line in options.HeaderLines.Where(l => !string.IsNullOrWhiteSpace(l))) sb.AppendLine(line.Trim());
            sb.AppendLine();
        }
        var paragraphs = Paragraphs(entries, options);
        foreach (var p in paragraphs)
        {
            sb.Append(Prefix(p, options, hours));
            sb.AppendLine(p.Text);
            if (options.Layout != TranscriptLayout.Lines) sb.AppendLine();
        }
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string Prefix(TranscriptParagraph p, TranscriptExportOptions options, bool hours)
    {
        if (options.Layout == TranscriptLayout.Plain) return "";
        var sb = new StringBuilder();
        if (options.Timestamps) sb.Append('[').Append(Time(p.Start, hours)).Append("] ");
        if (options.Speakers && p.Speaker.Length > 0) sb.Append(p.Speaker).Append(": ");
        return sb.ToString();
    }

    public static string ToMarkdown(IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        bool hours = NeedsHours(entries);
        var sb = new StringBuilder();
        if (options.Header && !string.IsNullOrWhiteSpace(options.Title))
        {
            sb.Append("# ").AppendLine(options.Title.Trim()).AppendLine();
            foreach (var line in options.HeaderLines.Where(l => !string.IsNullOrWhiteSpace(l))) sb.Append("*").Append(line.Trim()).AppendLine("*  ");
            sb.AppendLine();
        }
        foreach (var p in Paragraphs(entries, options))
        {
            if (options.Layout != TranscriptLayout.Plain)
            {
                if (options.Timestamps) sb.Append('`').Append(Time(p.Start, hours)).Append("` ");
                if (options.Speakers && p.Speaker.Length > 0) sb.Append("**").Append(p.Speaker).Append(":** ");
            }
            sb.Append(p.Text).AppendLine(options.Layout == TranscriptLayout.Lines ? "  " : "");
            if (options.Layout != TranscriptLayout.Lines) sb.AppendLine();
        }
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    // ------------------------------------------------------------------ Untertitel

    /// <summary>Teilt Sätze in gut lesbare Einblendungen (Wortgrenzen, höchstens N Wörter und S Sekunden).</summary>
    public static IReadOnlyList<TranscriptEntry> Captions(IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        var result = new List<TranscriptEntry>();
        int maxWords = Math.Max(1, options.CaptionWords);
        double maxSeconds = Math.Max(1, options.CaptionSeconds);
        foreach (var entry in entries.OrderBy(e => e.Start))
        {
            if (entry.Words.Count == 0)
            {
                result.Add(entry);
                continue;
            }
            var chunk = new List<TranscriptWord>();
            foreach (var word in entry.Words)
            {
                if (chunk.Count > 0 && (chunk.Count >= maxWords || word.End - chunk[0].Start > maxSeconds ||
                    (chunk.Count >= 4 && (chunk[^1].Text.EndsWith(',') || EndsSentence(chunk[^1].Text)))))
                {
                    result.Add(new TranscriptEntry(chunk[0].Start, chunk[^1].End, entry.Speaker, Join(chunk)) { Words = chunk.ToArray() });
                    chunk = new List<TranscriptWord>();
                }
                chunk.Add(word);
            }
            if (chunk.Count > 0) result.Add(new TranscriptEntry(chunk[0].Start, chunk[^1].End, entry.Speaker, Join(chunk)) { Words = chunk.ToArray() });
        }
        // Mindestdauer und keine Überlappung
        for (int i = 0; i < result.Count; i++)
        {
            double end = Math.Max(result[i].End, result[i].Start + 0.7);
            if (i + 1 < result.Count) end = Math.Min(end, Math.Max(result[i].Start + 0.2, result[i + 1].Start - 0.02));
            result[i] = result[i] with { End = end };
        }
        return result;
    }

    private static string CaptionText(TranscriptEntry e, TranscriptExportOptions options) =>
        options.CaptionSpeakers && e.Speaker.Length > 0 ? $"{e.Speaker}: {e.Text}" : e.Text;

    public static string ToSrt(IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        var sb = new StringBuilder();
        int i = 1;
        foreach (var c in Captions(entries, options))
        {
            sb.Append(i++).Append('\n');
            sb.Append(Common.TimeFormat.Srt(c.Start)).Append(" --> ").Append(Common.TimeFormat.Srt(c.End)).Append('\n');
            sb.Append(Wrap(CaptionText(c, options))).Append("\n\n");
        }
        return sb.ToString();
    }

    public static string ToVtt(IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        var sb = new StringBuilder("WEBVTT\n\n");
        foreach (var c in Captions(entries, options))
        {
            sb.Append(Common.TimeFormat.Vtt(c.Start)).Append(" --> ").Append(Common.TimeFormat.Vtt(c.End)).Append('\n');
            // Sprecher als WebVTT-Stimme: Player können sie anzeigen oder einfärben.
            var text = Wrap(c.Text.Replace("<", "‹").Replace(">", "›"));
            sb.Append(c.Speaker.Length > 0 ? $"<v {c.Speaker.Replace(">", "")}>{text}" : text).Append("\n\n");
        }
        return sb.ToString();
    }

    /// <summary>Synchronisierter Liedtext: Musikplayer zeigen den Text zeilenweise mitlaufend an.</summary>
    public static string ToLrc(IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(options.Title)) sb.Append("[ti:").Append(options.Title.Replace("]", ")")).Append("]\n");
        sb.Append("[re:Lass mal quatschen Podcast]\n");
        foreach (var c in Captions(entries, options))
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, c.Start));
            sb.Append(CultureInfo.InvariantCulture, $"[{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}]");
            sb.Append(CaptionText(c, options).Replace('\n', ' ')).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Transkript-Format der Podcast-Namespace-Spezifikation (podcast:transcript, type application/json).</summary>
    public static string ToPodcastJson(IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        var segments = Captions(entries, options).Select(c => new Dictionary<string, object>
        {
            ["speaker"] = c.Speaker,
            ["startTime"] = Math.Round(c.Start, 3),
            ["endTime"] = Math.Round(c.End, 3),
            ["body"] = c.Text,
        });
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["version"] = "1.0.0", ["segments"] = segments },
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>Bricht lange Untertitel in höchstens zwei ausgewogene Zeilen um.</summary>
    public static string Wrap(string text, int max = 42)
    {
        text = text.Replace('\n', ' ').Trim();
        if (text.Length <= max) return text;
        int middle = text.Length / 2, best = -1;
        for (int d = 0; d < middle; d++)
        {
            if (middle + d < text.Length && text[middle + d] == ' ') { best = middle + d; break; }
            if (middle - d > 0 && text[middle - d] == ' ') { best = middle - d; break; }
        }
        return best < 0 ? text : text[..best] + "\n" + text[(best + 1)..];
    }

    // ------------------------------------------------------------------ Datei

    public static void Write(string path, TranscriptFormat format, IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        if (format == TranscriptFormat.Word)
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            WriteDocx(stream, entries, options);
            return;
        }
        var text = format switch
        {
            TranscriptFormat.Markdown => ToMarkdown(entries, options),
            TranscriptFormat.Srt => ToSrt(entries, options),
            TranscriptFormat.WebVtt => ToVtt(entries, options),
            TranscriptFormat.Lrc => ToLrc(entries, options),
            TranscriptFormat.PodcastJson => ToPodcastJson(entries, options),
            _ => ToText(entries, options),
        };
        // Text mit BOM, damit Windows-Editor und Word Umlaute sicher erkennen; Untertitel ohne BOM für Player.
        bool bom = format is TranscriptFormat.Text or TranscriptFormat.Markdown;
        File.WriteAllText(path, text, new UTF8Encoding(bom));
    }

    // ------------------------------------------------------------------ Word (DOCX)

    private static readonly string[] SpeakerColors = { "1F6FB2", "B2421F", "2E8540", "7A3FB0", "B07A1F", "1F8A8A", "B01F6B", "566573" };

    /// <summary>Schreibt ein echtes Word-Dokument (Office Open XML) – ohne zusätzliche Bibliothek.</summary>
    public static void WriteDocx(Stream output, IReadOnlyList<TranscriptEntry> entries, TranscriptExportOptions options)
    {
        bool hours = NeedsHours(entries);
        var speakers = entries.Select(e => e.Speaker).Where(s => s.Length > 0).Distinct().ToList();
        var body = new StringBuilder();
        if (options.Header && !string.IsNullOrWhiteSpace(options.Title))
        {
            body.Append(Para("Title", Run(options.Title.Trim())));
            foreach (var line in options.HeaderLines.Where(l => !string.IsNullOrWhiteSpace(l)))
                body.Append(Para("Subtitle", Run(line.Trim())));
        }
        foreach (var p in Paragraphs(entries, options))
        {
            var runs = new StringBuilder();
            if (options.Layout != TranscriptLayout.Plain)
            {
                if (options.Timestamps) runs.Append(Run(Time(p.Start, hours) + "  ", color: "808080", size: 18));
                if (options.Speakers && p.Speaker.Length > 0)
                {
                    var color = SpeakerColors[Math.Max(0, speakers.IndexOf(p.Speaker)) % SpeakerColors.Length];
                    runs.Append(Run(p.Speaker + ": ", bold: true, color: color));
                }
            }
            runs.Append(Run(p.Text));
            body.Append(Para(options.Layout == TranscriptLayout.Lines ? "Compact" : "Normal", runs.ToString()));
        }

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Entry(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
              <Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>
              <Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>
            </Types>
            """);
        Entry(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
            </Relationships>
            """);
        Entry(zip, "word/_rels/document.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
            </Relationships>
            """);
        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        Entry(zip, "docProps/core.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <dc:title>{Xml(options.Title ?? "Transkript")}</dc:title>
              <dc:creator>Lass mal quatschen Podcast</dc:creator>
              <dcterms:created xsi:type="dcterms:W3CDTF">{now}</dcterms:created>
            </cp:coreProperties>
            """);
        Entry(zip, "word/styles.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:docDefaults>
                <w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:cs="Calibri" w:eastAsia="Calibri"/><w:sz w:val="22"/><w:lang w:val="de-DE"/></w:rPr></w:rPrDefault>
                <w:pPrDefault><w:pPr><w:spacing w:after="160" w:line="288" w:lineRule="auto"/></w:pPr></w:pPrDefault>
              </w:docDefaults>
              <w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/><w:qFormat/></w:style>
              <w:style w:type="paragraph" w:styleId="Compact"><w:name w:val="Kompakt"/><w:basedOn w:val="Normal"/><w:pPr><w:spacing w:after="40"/></w:pPr></w:style>
              <w:style w:type="paragraph" w:styleId="Title"><w:name w:val="Title"/><w:basedOn w:val="Normal"/><w:qFormat/><w:pPr><w:spacing w:after="120"/></w:pPr><w:rPr><w:rFonts w:ascii="Calibri Light" w:hAnsi="Calibri Light"/><w:sz w:val="48"/></w:rPr></w:style>
              <w:style w:type="paragraph" w:styleId="Subtitle"><w:name w:val="Subtitle"/><w:basedOn w:val="Normal"/><w:qFormat/><w:pPr><w:spacing w:after="40"/></w:pPr><w:rPr><w:color w:val="666666"/><w:sz w:val="20"/></w:rPr></w:style>
            </w:styles>
            """);
        Entry(zip, "word/document.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body>{body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1417" w:right="1417" w:bottom="1134" w:left="1417" w:header="708" w:footer="708" w:gutter="0"/></w:sectPr></w:body>
            </w:document>
            """);

        static string Para(string style, string runs) => $"<w:p><w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>{runs}</w:p>";
        static string Run(string text, bool bold = false, string? color = null, int? size = null)
        {
            var props = new StringBuilder();
            if (bold) props.Append("<w:b/>");
            if (color != null) props.Append("<w:color w:val=\"").Append(color).Append("\"/>");
            if (size != null) props.Append("<w:sz w:val=\"").Append(size.Value).Append("\"/>");
            var rpr = props.Length > 0 ? $"<w:rPr>{props}</w:rPr>" : "";
            return $"<w:r>{rpr}<w:t xml:space=\"preserve\">{Xml(text)}</w:t></w:r>";
        }
        static void Entry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content.TrimStart());
        }
    }

    /// <summary>Maskiert XML und entfernt Steuerzeichen, die Word ablehnen würde.</summary>
    public static string Xml(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\t': case '\n': case '\r': sb.Append(' '); break;
                default:
                    if (ch >= 0x20 && ch != '￾' && ch != '￿') sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }
}
