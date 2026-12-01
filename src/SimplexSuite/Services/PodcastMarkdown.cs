using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace SimplexSuite.Services;

internal static class PodcastMarkdown
{
    public static void Render(RichTextBlock target, string text)
    {
        target.Blocks.Clear();
        foreach (var block in Markdown.Parse(text)) AppendBlock(target, block, "");
    }

    private static void AppendBlock(RichTextBlock target, Markdig.Syntax.Block block, string prefix)
    {
        switch (block)
        {
            case HeadingBlock heading:
                var h = new Paragraph { FontSize = heading.Level <= 2 ? 19 : 16, FontWeight = FontWeights.SemiBold };
                AppendInlines(h.Inlines, heading.Inline);
                target.Blocks.Add(h);
                break;
            case ListBlock list:
                int i = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                foreach (var item in list)
                    AppendBlock(target, item, prefix + (list.IsOrdered ? $"{i++}. " : "• "));
                break;
            case LeafBlock leaf:
                var p = new Paragraph();
                if (prefix.Length > 0) p.Inlines.Add(new Run { Text = prefix });
                if (leaf.Inline != null) AppendInlines(p.Inlines, leaf.Inline);
                else p.Inlines.Add(new Run { Text = leaf.Lines.ToString() });
                target.Blocks.Add(p);
                break;
            case ContainerBlock children:
                foreach (var child in children) AppendBlock(target, child, prefix);
                break;
        }
    }

    private static void AppendInlines(InlineCollection target, ContainerInline? source)
    {
        if (source == null) return;
        foreach (var child in source)
            switch (child)
            {
                case LiteralInline literal:
                    target.Add(new Run { Text = literal.Content.ToString() });
                    break;
                case CodeInline code:
                    target.Add(new Run { Text = code.Content });
                    break;
                case LineBreakInline:
                    target.Add(new LineBreak());
                    break;
                case EmphasisInline emphasis:
                    Span span = emphasis.DelimiterCount > 1 ? new Bold() : new Italic();
                    AppendInlines(span.Inlines, emphasis);
                    target.Add(span);
                    break;
                case ContainerInline nested:
                    AppendInlines(target, nested);
                    break;
            }
    }
}
