using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Assistant.Understand.Assist.Chat;

/// <summary>One block of written text: a title, a list item, or a paragraph.</summary>
/// <param name="Style">heading_1, bullet, numbered or normal.</param>
public sealed record ComposedBlock(string Style, string Text)
{
    public const string Heading = "heading_1";
    public const string Bullet = "bullet";
    public const string Numbered = "numbered";
    public const string Normal = "normal";
}

/// <summary>
/// Written text (21 Dec 2026, understand.yaml chat): what the writer request gave back, read into blocks, and the
/// same text as plain lines for an app with no styles. The writer is asked for a small layout: "# " before a title,
/// "- " before a bullet, "1. " before a numbered item, an empty line between paragraphs. Anything around the text
/// that a small model adds anyway ("Here is your note:", quotes, a code fence, a closing remark) is taken off.
/// </summary>
public static partial class ChatText
{
    /// <summary>
    /// "[Name]", "[Your Name]", "[Date]" (29 Dec 2026: at the end of a letter, although the model is told to write around what it doesn't know): it goes, and with it a
    /// line that is nothing else. "Dear [Landlord's Name]," becomes "Hello,".
    /// </summary>
    private static string WithoutGaps(string text)
    {
        if (!text.Contains('[')) return text;
        text = GreetingGap().Replace(text, "Hello$1");
        return string.Join('\n', text.Split('\n').Where(l => !Gap().IsMatch(l) || Gap().Replace(l, "").Trim(' ', ',', '.', '-', ':').Length > 0).Select(l => Gap().Replace(l, "").TrimEnd()));
    }

    [GeneratedRegex(@"\b(?:Dear|Hi|Hello|Hey)\s+\[[^\[\]\n]{1,40}\](\s*[,!:]?)", RegexOptions.IgnoreCase)]
    private static partial Regex GreetingGap();

    [GeneratedRegex(@"[ \t]*\[(?:[^\[\]\n]{0,30}\b)?(?:name|date|address|phone|number|email|company|title|position|contact|signature|time|place|location)\b[^\[\]\n]{0,20}\]", RegexOptions.IgnoreCase)]
    private static partial Regex Gap();

    /// <summary>The blocks of a writer's answer; empty when there is no text in it.</summary>
    public static IReadOnlyList<ComposedBlock> Parse(string answer)
    {
        var lines = WithoutGaps(Clean(answer)).Split('\n').Select(l => l.TrimEnd()).ToList();
        var blocks = new List<ComposedBlock>();
        var paragraph = new StringBuilder();
        void EndParagraph()
        {
            if (paragraph.Length > 0) blocks.Add(new(ComposedBlock.Normal, paragraph.ToString().Trim()));
            paragraph.Clear();
        }
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                EndParagraph();
                continue;
            }
            if (HeadingLine().Match(line) is { Success: true } h)
            {
                EndParagraph();
                blocks.Add(new(ComposedBlock.Heading, Inline(h.Groups[1].Value)));
                continue;
            }
            if (BulletLine().Match(line) is { Success: true } b)
            {
                EndParagraph();
                blocks.Add(new(ComposedBlock.Bullet, Inline(b.Groups[1].Value)));
                continue;
            }
            if (NumberedLine().Match(line) is { Success: true } n)
            {
                EndParagraph();
                blocks.Add(new(ComposedBlock.Numbered, Inline(n.Groups[1].Value)));
                continue;
            }
            // A line of its own in a letter ("Dear Priya,", "Love,") stays a line: a paragraph is one line per line of the answer.
            if (paragraph.Length > 0) paragraph.Append('\n');
            paragraph.Append(Inline(line));
        }
        EndParagraph();
        return [.. blocks.Where(b => b.Text.Length > 0)];
    }

    /// <summary>
    /// The text for an app with no styles: the title on its line, then an empty line; paragraphs with an empty line
    /// between; list items one to a line, "- " and "1. " kept, numbers counted again from 1 in each list.
    /// </summary>
    public static string Plain(IReadOnlyList<ComposedBlock> blocks)
    {
        var sb = new StringBuilder();
        string? before = null;
        var number = 0;
        foreach (var block in blocks)
        {
            var listItem = block.Style is ComposedBlock.Bullet or ComposedBlock.Numbered;
            if (before is not null) sb.Append(listItem && before == block.Style ? "\n" : "\n\n");
            number = block.Style == ComposedBlock.Numbered ? (before == ComposedBlock.Numbered ? number + 1 : 1) : 0;
            sb.Append(block.Style switch
            {
                ComposedBlock.Bullet => "- " + block.Text,
                ComposedBlock.Numbered => $"{number}. {block.Text}",
                _ => block.Text,
            });
            before = block.Style;
        }
        return sb.ToString();
    }

    /// <summary>The blocks in the writer's own layout ("# " title, "- " and "1. " items), for a rewrite request.</summary>
    public static string Markup(IReadOnlyList<ComposedBlock> blocks) =>
        Plain([.. blocks.Select(b => b.Style == ComposedBlock.Heading ? b with { Style = ComposedBlock.Normal, Text = "# " + b.Text } : b)]);

    /// <summary>type_text's args.layout: the blocks, for an app with styles (Block 10 decides from the field).</summary>
    public static JsonArray Layout(IReadOnlyList<ComposedBlock> blocks) =>
        [.. blocks.Select(b => (JsonNode)new JsonObject { ["style"] = b.Style, ["text"] = b.Text })];

    /// <summary>How many words the text has.</summary>
    public static int Words(IReadOnlyList<ComposedBlock> blocks) =>
        blocks.Sum(b => b.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);

    /// <summary>
    /// The text alone: no code fence, no quotes around all of it, no "Here is ..." line before it and no
    /// "Let me know ..." / "I hope this helps" line after it, no thinking.
    /// </summary>
    public static string Clean(string answer)
    {
        var text = answer.Replace("\r\n", "\n", StringComparison.Ordinal);
        var think = text.IndexOf("</think>", StringComparison.Ordinal);
        if (think >= 0) text = text[(think + "</think>".Length)..];
        text = Fence().Replace(text, "").Trim();
        var lines = text.Split('\n').ToList();
        while (lines.Count > 0 && (lines[0].Trim().Length == 0 || Preface().IsMatch(lines[0].Trim()))) lines.RemoveAt(0);
        while (lines.Count > 0 && (lines[^1].Trim().Length == 0 || Afterword().IsMatch(lines[^1].Trim()))) lines.RemoveAt(lines.Count - 1);
        text = string.Join('\n', lines).Trim();
        if (text.Length > 1 && text[0] is '"' or '“' && text[^1] is '"' or '”' && text.Count(c => c is '"' or '“' or '”') == 2) text = text[1..^1].Trim();
        return text;
    }

    /// <summary>**bold**, *italic* and `code` marks inside a line, taken off: styles inside a line are not typed.</summary>
    private static string Inline(string text) => Marks().Replace(text, "$2").Trim();

    [GeneratedRegex(@"^#{1,3}\s+(.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^(?:[-*•])\s+(.+)$")]
    private static partial Regex BulletLine();

    [GeneratedRegex(@"^\d{1,2}[.)]\s+(.+)$")]
    private static partial Regex NumberedLine();

    [GeneratedRegex(@"(\*\*|__|\*|`)(.+?)\1")]
    private static partial Regex Marks();

    [GeneratedRegex(@"^```[a-z]*\s*$|^```\s*$", RegexOptions.Multiline)]
    private static partial Regex Fence();

    /// <summary>"Sure! Here is your note:", "Here's a short poem:", "Certainly." on a line of their own.</summary>
    [GeneratedRegex(@"^(?:(?:sure|certainly|of course|okay|ok)[,!.]?\s*)?here(?:'s| is| are)\b.{0,80}:$|^(?:sure|certainly|of course)[!.]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Preface();

    [GeneratedRegex(@"^(let me know|i hope|hope this|feel free|would you like|do you want|if you('d| would) like)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Afterword();
}
