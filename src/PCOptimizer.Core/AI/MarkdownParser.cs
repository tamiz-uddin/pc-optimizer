using System.Text;
using System.Text.RegularExpressions;

namespace PCOptimizer.Core.AI;

public enum MdBlockKind
{
    Paragraph,
    Heading,
    NumberedItem,
    BulletItem,
    CodeBlock,
    Blockquote,
    HorizontalRule,
    Table,
}

public enum MdInlineKind
{
    Plain,
    Bold,
    Italic,
    BoldItalic,
    Code,
    Strikethrough,
    Link,
}

public sealed record MdInline(MdInlineKind Kind, string Text, string? Url = null);

public sealed record MdBlock(
    MdBlockKind Kind,
    string RawText = "",
    int Level = 0,
    string? Marker = null,
    List<MdInline>? Inlines = null,
    List<List<string>>? TableRows = null);

/// <summary>
/// Pure, zero-dependency, AOT-safe Markdown AST parser for dynamic AI response rendering.
/// Handles headings (# and standalone **Section** lines), numbered &amp; nested bullet lists,
/// fenced code blocks, blockquotes, tables, horizontal rules, and inline formatting.
/// </summary>
public static partial class MarkdownParser
{
    public static List<MdBlock> Parse(string? markdown)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrWhiteSpace(markdown)) return blocks;

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int i = 0;

        while (i < lines.Length)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                i++;
                continue;
            }

            // Fenced code block (```lang ... ```)
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                string lang = trimmed.Length > 3 ? trimmed[3..].Trim() : "";
                var code = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    if (code.Length > 0) code.AppendLine();
                    code.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                blocks.Add(new MdBlock(MdBlockKind.CodeBlock, code.ToString(), Marker: lang));
                continue;
            }

            // Horizontal rule (---, ***, ___)
            if (HrRegex().IsMatch(trimmed))
            {
                blocks.Add(new MdBlock(MdBlockKind.HorizontalRule));
                i++;
                continue;
            }

            // ATX Heading (# / ## / ###)
            var heading = HeadingRegex().Match(trimmed);
            if (heading.Success)
            {
                int level = heading.Groups[1].Value.Length;
                string text = StripOuterBold(heading.Groups[2].Value.Trim());
                blocks.Add(new MdBlock(MdBlockKind.Heading, text, Level: level, Inlines: ParseInlines(text)));
                i++;
                continue;
            }

            // Standalone bold section title (e.g. "**1. Overall Summary**" or "**Top Priority Fixes:**")
            var boldHeading = StandaloneBoldRegex().Match(trimmed);
            if (boldHeading.Success)
            {
                string text = boldHeading.Groups[1].Value.Trim();
                blocks.Add(new MdBlock(MdBlockKind.Heading, text, Level: 3, Inlines: ParseInlines(text)));
                i++;
                continue;
            }

            // Blockquote (> ...)
            if (trimmed.StartsWith('>'))
            {
                var quote = new StringBuilder();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    string qLine = lines[i].TrimStart()[1..].Trim();
                    if (quote.Length > 0 && qLine.Length > 0) quote.Append(' ');
                    quote.Append(qLine);
                    i++;
                }
                string qText = quote.ToString();
                blocks.Add(new MdBlock(MdBlockKind.Blockquote, qText, Inlines: ParseInlines(qText)));
                continue;
            }

            // Markdown table (| a | b | followed by | --- | --- |)
            if (trimmed.Contains('|') && i + 1 < lines.Length && TableSeparatorRegex().IsMatch(lines[i + 1].Trim()))
            {
                var rows = new List<List<string>>();
                rows.Add(SplitTableRow(trimmed));
                i += 2; // skip header + separator
                while (i < lines.Length && lines[i].Trim().Contains('|'))
                {
                    var row = SplitTableRow(lines[i].Trim());
                    if (row.Count > 0) rows.Add(row);
                    i++;
                }
                blocks.Add(new MdBlock(MdBlockKind.Table, TableRows: rows));
                continue;
            }

            // Numbered list item (e.g. "1. **Restart:** ...")
            int indent = CountLeadingSpaces(line) / 2;
            var numMatch = NumberedItemRegex().Match(trimmed);
            if (numMatch.Success)
            {
                string num = numMatch.Groups[1].Value;
                string content = numMatch.Groups[2].Value.Trim();
                blocks.Add(new MdBlock(MdBlockKind.NumberedItem, content, Level: Math.Min(indent, 3), Marker: num, Inlines: ParseInlines(content)));
                i++;
                continue;
            }

            // Bullet list item (- / * / •)
            var bulletMatch = BulletItemRegex().Match(trimmed);
            if (bulletMatch.Success)
            {
                string content = bulletMatch.Groups[1].Value.Trim();
                blocks.Add(new MdBlock(MdBlockKind.BulletItem, content, Level: Math.Min(indent, 3), Inlines: ParseInlines(content)));
                i++;
                continue;
            }

            // Regular paragraph (merge consecutive plain lines)
            var para = new StringBuilder(trimmed);
            i++;
            while (i < lines.Length)
            {
                string next = lines[i].Trim();
                if (string.IsNullOrEmpty(next)
                    || next.StartsWith("```", StringComparison.Ordinal)
                    || next.StartsWith('>')
                    || HrRegex().IsMatch(next)
                    || HeadingRegex().IsMatch(next)
                    || StandaloneBoldRegex().IsMatch(next)
                    || NumberedItemRegex().IsMatch(next)
                    || BulletItemRegex().IsMatch(next))
                    break;
                para.Append(' ').Append(next);
                i++;
            }

            string paraText = para.ToString();
            blocks.Add(new MdBlock(MdBlockKind.Paragraph, paraText, Inlines: ParseInlines(paraText)));
        }

        return blocks;
    }

    public static List<MdInline> ParseInlines(string text)
    {
        var result = new List<MdInline>();
        if (string.IsNullOrEmpty(text)) return result;

        int pos = 0;
        foreach (Match m in InlineTokenRegex().Matches(text))
        {
            if (m.Index > pos)
                result.Add(new MdInline(MdInlineKind.Plain, text[pos..m.Index]));

            if (m.Groups["bolditalic"].Success)
                result.Add(new MdInline(MdInlineKind.BoldItalic, m.Groups["bolditalic"].Value));
            else if (m.Groups["bold"].Success)
                result.Add(new MdInline(MdInlineKind.Bold, m.Groups["bold"].Value));
            else if (m.Groups["bold2"].Success)
                result.Add(new MdInline(MdInlineKind.Bold, m.Groups["bold2"].Value));
            else if (m.Groups["code"].Success)
                result.Add(new MdInline(MdInlineKind.Code, m.Groups["code"].Value));
            else if (m.Groups["strike"].Success)
                result.Add(new MdInline(MdInlineKind.Strikethrough, m.Groups["strike"].Value));
            else if (m.Groups["linktext"].Success)
                result.Add(new MdInline(MdInlineKind.Link, m.Groups["linktext"].Value, m.Groups["linkurl"].Value));
            else if (m.Groups["italic"].Success)
                result.Add(new MdInline(MdInlineKind.Italic, m.Groups["italic"].Value));

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
            result.Add(new MdInline(MdInlineKind.Plain, text[pos..]));

        return result;
    }

    private static string StripOuterBold(string text)
    {
        if (text.Length > 4 && text.StartsWith("**", StringComparison.Ordinal) && text.EndsWith("**", StringComparison.Ordinal))
            return text[2..^2].Trim();
        return text;
    }

    private static int CountLeadingSpaces(string line)
    {
        int count = 0;
        foreach (char c in line)
        {
            if (c == ' ') count++;
            else if (c == '\t') count += 2;
            else break;
        }
        return count;
    }

    private static List<string> SplitTableRow(string row)
    {
        string trimmed = row.Trim().Trim('|');
        return trimmed.Split('|').Select(c => c.Trim()).ToList();
    }

    [GeneratedRegex(@"^([-*_])\1{2,}$")]
    private static partial Regex HrRegex();

    [GeneratedRegex(@"^(#{1,4})\s+(.+)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\*\*([^*]{2,90})\*\*:?$")]
    private static partial Regex StandaloneBoldRegex();

    [GeneratedRegex(@"^\|?(\s*:?-{2,}:?\s*\|)+\s*:?-{2,}:?\s*\|?$")]
    private static partial Regex TableSeparatorRegex();

    [GeneratedRegex(@"^(\d+)[.)]\s+(.+)$")]
    private static partial Regex NumberedItemRegex();

    [GeneratedRegex(@"^[-*•]\s+(.+)$")]
    private static partial Regex BulletItemRegex();

    [GeneratedRegex(@"\*\*\*(?<bolditalic>[^*]+?)\*\*\*|\*\*(?<bold>[^*]+?)\*\*|__(?<bold2>[^_]+?)__|`(?<code>[^`]+?)`|~~(?<strike>[^~]+?)~~|\[(?<linktext>[^\]]+?)\]\((?<linkurl>https?://[^)\s]+)\)|\*(?<italic>[^*\n]+?)\*")]
    private static partial Regex InlineTokenRegex();
}
