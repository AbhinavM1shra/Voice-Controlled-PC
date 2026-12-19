using Assistant.Understand.Commands;

namespace Assistant.Understand.Assist;

/// <summary>One word OCR read in the window the image shows. Rect is [x, y, width, height] in physical screen pixels.</summary>
public sealed record SlmTextWord(string Text, IReadOnlyList<int> Rect);

/// <summary>One line of words as the OCR engine grouped them, rects in physical screen pixels. Memory only, never logged.</summary>
public sealed record SlmTextLine(string Text, IReadOnlyList<int> Rect, IReadOnlyList<SlmTextWord> Words);

/// <summary>Where the point goes relative to the words named.</summary>
public enum TextRelation
{
    On,
    After,
    Before,
    Below,
    Above,
}

/// <summary>
/// A point placed by <see cref="TextAnchor"/>: on screen, with what was matched. <see cref="Candidates"/>
/// is how many places matched equally well; <see cref="Points"/> has each of them in reading order
/// (the first is <see cref="X"/>, <see cref="Y"/>).
/// </summary>
public sealed record TextAnchorHit(int X, int Y, string Label, TextRelation Relation, int Candidates, IReadOnlyList<(int X, int Y)> Points)
{
    /// <summary>The candidate nearest (<paramref name="x"/>, <paramref name="y"/>) on screen.</summary>
    public (int X, int Y) Nearest(int x, int y) =>
        Points.OrderBy(p => ((double)(p.X - x) * (p.X - x)) + ((double)(p.Y - y) * (p.Y - y))).First();
}

/// <summary>
/// OCR text pointing (17 Dec 2026): "click the word Accuracy", "put the cursor after the word
/// Costs", "the blank space to the right of Costs", "the line below Accuracy". The vision aim
/// missed words inside a document by tens of pixels; OCR knows where each word is, so a phrase
/// that names words on screen is placed by arithmetic, with no model call. Deterministic: the
/// words are matched against runs of consecutive OCR words within one line (exact first, then
/// each word at least <see cref="FuzzyAtLeast"/> similar), and the point is put on, after,
/// before, below or above the matched span.
/// </summary>
public static class TextAnchor
{
    /// <summary>A fuzzy word match needs this Levenshtein similarity (1 - distance / longer length) per word.</summary>
    public const double FuzzyAtLeast = 0.8;

    /// <summary>Relation phrases, longest first within each; matched as whole words.</summary>
    private static readonly (string[] Words, TextRelation Relation, bool LineEnd)[] Markers = Build(
        ("the line after", TextRelation.Below, false), ("line after", TextRelation.Below, false),
        ("the line before", TextRelation.Above, false), ("line before", TextRelation.Above, false),
        ("on the right of", TextRelation.After, false), ("to the right of", TextRelation.After, false), ("right of", TextRelation.After, false),
        ("on the left of", TextRelation.Before, false), ("to the left of", TextRelation.Before, false), ("left of", TextRelation.Before, false),
        ("at the end of", TextRelation.After, true), ("the end of", TextRelation.After, true), ("end of", TextRelation.After, true),
        ("at the start of", TextRelation.Before, true), ("the start of", TextRelation.Before, true), ("start of", TextRelation.Before, true),
        ("at the beginning of", TextRelation.Before, true), ("the beginning of", TextRelation.Before, true), ("beginning of", TextRelation.Before, true),
        ("in front of", TextRelation.Before, false), ("next to", TextRelation.After, false),
        ("right after", TextRelation.After, false), ("just after", TextRelation.After, false), ("after", TextRelation.After, false), ("behind", TextRelation.After, false),
        ("right before", TextRelation.Before, false), ("just before", TextRelation.Before, false), ("before", TextRelation.Before, false),
        ("underneath", TextRelation.Below, false), ("below", TextRelation.Below, false), ("under", TextRelation.Below, false), ("beneath", TextRelation.Below, false),
        ("above", TextRelation.Above, false), ("over", TextRelation.Above, false));

    /// <summary>Verbs that may still lead the words (a planner label, or words passed whole).</summary>
    private static readonly string[][] Verbs = [.. new[]
    {
        "put the cursor", "place the cursor", "move the cursor", "put the caret", "place the caret", "move the caret",
        "put my cursor", "move my cursor", "set the cursor", "double click", "click on", "tap on", "click", "tap", "select", "press", "go to",
    }.Select(v => v.Split(' ')).OrderByDescending(v => v.Length)];

    /// <summary>Words that say "text" or "a spot", taken off the front of the target.</summary>
    private static readonly HashSet<string> Fillers =
    [
        "the", "a", "an", "word", "words", "text", "line", "phrase", "of", "on", "at", "in", "to", "blank", "empty", "space", "spot",
        "area", "containing", "contains", "with", "that", "says", "saying", "called", "reads", "reading", "where", "it", "is", "just", "occurrence", "instance",
    ];

    /// <summary>Words that say the target is text (not a control): the anchor is tried before a numbered control.</summary>
    private static readonly HashSet<string> TextCues = ["word", "words", "text", "line", "phrase", "cursor", "caret"];

    /// <summary>
    /// What the words ask for.
    /// </summary>
    /// <param name="Relation">Where the point goes relative to the target.</param>
    /// <param name="Target">The words to find.</param>
    /// <param name="LineEdge">"the end of the line with X": the line's edge, not the words'.</param>
    /// <param name="Explicit">The words say they mean text: a cue word, a quote, a relation, an ordinal, a line number or an anchor.</param>
    public sealed record Request(TextRelation Relation, IReadOnlyList<string> Target, bool LineEdge, bool Explicit)
    {
        /// <summary>A cue word ("the word", "the line", "the text", "the phrase", a cursor verb) or a quote: text is named outright.</summary>
        public bool NamesText { get; init; }

        /// <summary>"the second X": 1-based place in reading order among the matches; -1 for "the last X".</summary>
        public int? Ordinal { get; init; }

        /// <summary>"X on line 3": the line of the text area, counted from its top line by line spacing.</summary>
        public int? LineNumber { get; init; }

        /// <summary>"X below Y": the words Y that pick among several X.</summary>
        public IReadOnlyList<string>? Anchor { get; init; }

        /// <summary>Which way from <see cref="Anchor"/> the X is.</summary>
        public TextRelation AnchorRelation { get; init; }

        /// <summary>A choice among several matches is made by the words themselves (ordinal, line or anchor).</summary>
        public bool Picks => Ordinal is not null || LineNumber is not null || Anchor is not null;
    }

    private static readonly Dictionary<string, int> Ordinals = new()
    {
        ["first"] = 1, ["1st"] = 1, ["second"] = 2, ["2nd"] = 2, ["third"] = 3, ["3rd"] = 3, ["fourth"] = 4, ["4th"] = 4,
        ["fifth"] = 5, ["5th"] = 5, ["sixth"] = 6, ["6th"] = 6, ["seventh"] = 7, ["7th"] = 7, ["eighth"] = 8, ["8th"] = 8,
        ["ninth"] = 9, ["9th"] = 9, ["tenth"] = 10, ["10th"] = 10, ["last"] = -1,
    };

    private static readonly Dictionary<string, int> Numbers = new()
    {
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9,
        ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16,
        ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19, ["twenty"] = 20,
    };

    /// <summary>
    /// Reads <paramref name="words"/> ("the blank space to the right of the word Costs", "the second
    /// results", "results below Accuracy", "results on line 4") into a relation and the words to
    /// find, or null when no target words are left.
    /// </summary>
    public static Request? Parse(string words)
    {
        var quoted = Quoted(words, out var outside);
        var tokens = Tokens(outside);
        // A cue names text when it leads a phrase ("the word X", "this line"), not inside one ("a new line").
        var namesText = quoted is not null || tokens.Where((t, i) => TextCues.Contains(t) && (i == 0 || tokens[i - 1] is "the" or "a" or "this" or "that")).Any();
        var at = 0;
        foreach (var verb in Verbs)
        {
            if (verb.Length <= tokens.Count && verb.Select((v, i) => tokens[i] == v).All(x => x))
            {
                at = verb.Length;
                break;
            }
        }
        tokens = tokens.Skip(at).ToList();
        var explicitly = namesText;

        var relation = TextRelation.On;
        var lineEdge = false;
        var rest = tokens;
        List<string>? anchor = null;
        var anchorRelation = TextRelation.On;
        for (var i = 0; i < tokens.Count; i++)
        {
            var hit = Markers.FirstOrDefault(m => i + m.Words.Length <= tokens.Count && m.Words.Select((w, k) => tokens[i + k] == w).All(x => x));
            if (hit.Words is null) continue;
            var after = tokens.Skip(i + hit.Words.Length).ToList();
            // "click the word over": the relation word is the target itself.
            if (quoted is null && Strip(after).Count == 0) continue;
            explicitly = true;
            var before = Strip([.. tokens.Take(i)]);
            if (quoted is null && before.Count > 0 && !hit.LineEnd)
            {
                // "results below Accuracy": click results, the one below Accuracy.
                anchor = Strip(after);
                anchorRelation = hit.Relation;
                rest = [.. tokens.Take(i)];
                break;
            }
            relation = hit.Relation;
            rest = after;
            // "the end of the line with Costs": the line's edge, not the words'.
            lineEdge = hit.LineEnd && after.Count > 0 && (after[0] == "line" || (after.Count > 1 && after[0] == "the" && after[1] == "line"));
            break;
        }
        var target = quoted is not null ? Tokens(quoted) : Strip(rest);
        var lineNumber = quoted is null ? LineNumberOf(target) : null;
        int? ordinal = null;
        if (quoted is null && target.Count > 1 && Ordinals.TryGetValue(target[0], out var place))
        {
            ordinal = place;
            target = Strip([.. target.Skip(1)]);
        }
        if (target.Count == 0 || anchor is { Count: 0 }) return null;
        return new Request(relation, target, lineEdge, explicitly || ordinal is not null || lineNumber is not null)
        {
            NamesText = namesText,
            Ordinal = ordinal,
            LineNumber = lineNumber,
            Anchor = anchor,
            AnchorRelation = anchorRelation,
        };
    }

    /// <summary>Takes "on line 4", "in line four" or "on the third line" off the end of <paramref name="target"/>; the number, or null.</summary>
    private static int? LineNumberOf(List<string> target)
    {
        var n = target.Count;
        if (n >= 4 && target[n - 3] is "on" or "in" && target[n - 2] == "line" && Number(target[n - 1]) is { } number)
        {
            target.RemoveRange(n - 3, 3);
            return number;
        }
        if (n >= 5 && target[n - 4] is "on" or "in" && target[n - 3] == "the" && target[n - 1] == "line"
            && Ordinals.TryGetValue(target[n - 2], out var place) && place > 0)
        {
            target.RemoveRange(n - 4, 4);
            return place;
        }
        return null;
    }

    /// <summary>The rect of the focused text field on <paramref name="screen"/> (where "line N" is counted), or null.</summary>
    public static IReadOnlyList<int>? ContentOf(Assistant.Contracts.ScreenSnapshot screen) =>
        screen.FocusedField is { } field
            ? screen.Controls.FirstOrDefault(c => c.Name == field.Name && c.ControlType == field.ControlType && c.Rect.Count == 4)?.Rect
            : null;

    private static int? Number(string word) =>
        int.TryParse(word, out var n) && n > 0 ? n : Numbers.TryGetValue(word, out var spoken) ? spoken : null;

    /// <summary>
    /// The point for <paramref name="words"/> on <paramref name="lines"/>, clamped inside
    /// <paramref name="area"/> ([x, y, width, height], when given); null when the words name nothing
    /// OCR read. With several equally good matches the hit has them all (<see cref="TextAnchorHit.Candidates"/>),
    /// unless the words pick one ("the second X", "X on line 3", "X below Y").
    /// </summary>
    public static TextAnchorHit? Resolve(string words, IReadOnlyList<SlmTextLine> lines, IReadOnlyList<int>? area = null, IReadOnlyList<int>? content = null) =>
        Parse(words) is { } request ? Resolve(request, lines, area, content) : null;

    /// <param name="content">The text area ([x, y, width, height]) whose lines "on line N" counts; null: every OCR line.</param>
    public static TextAnchorHit? Resolve(Request request, IReadOnlyList<SlmTextLine> lines, IReadOnlyList<int>? area = null, IReadOnlyList<int>? content = null)
    {
        var top = Candidates(request.Target, lines);
        if (top.Count == 0) return null;
        if (request.LineNumber is { } number)
        {
            top = [.. top.Where(m => LineOf(m, lines, content) == number)];
            if (top.Count == 0) return null;
        }
        if (request.Anchor is { } anchorWords)
        {
            if (Candidates(anchorWords, lines) is not [var anchor, ..]) return null;
            top = [Toward(top, anchor, request.AnchorRelation)];
        }
        if (request.Ordinal is { } place)
        {
            var index = place < 0 ? top.Count - 1 : place - 1;
            if (index >= top.Count) return null;
            top = [top[index]];
        }
        var points = top.Select(m => Place(request, m.Line, m.From, m.Count, lines, area)).ToList();
        var first = top[0];
        var label = string.Join(' ', first.Line.Words.Skip(first.From).Take(first.Count).Select(w => w.Text));
        return new TextAnchorHit(points[0].X, points[0].Y, label, request.Relation, top.Count, points);
    }

    /// <summary>A run of OCR words that matched, with its score and its rect on screen.</summary>
    private sealed record Found(double Score, SlmTextLine Line, int From, int Count)
    {
        public int Left => Line.Words.Skip(From).Take(Count).Min(w => w.Rect[0]);
        public int Right => Line.Words.Skip(From).Take(Count).Max(w => w.Rect[0] + w.Rect[2]);
        public double CentreX => (Left + Right) / 2.0;
        public double CentreY => Line.Rect[1] + (Line.Rect[3] / 2.0);
    }

    /// <summary>The best matches of <paramref name="words"/> (exact before fuzzy), in reading order.</summary>
    private static List<Found> Candidates(IReadOnlyList<string> words, IReadOnlyList<SlmTextLine> lines)
    {
        var target = words.Select(Norm).Where(t => t.Length > 0).ToList();
        if (lines.Count == 0 || target.Count == 0) return [];
        var joined = string.Concat(target);
        var matches = new List<Found>();
        foreach (var line in lines)
        {
            var read = line.Words.Select(w => Norm(w.Text)).ToList();
            for (var i = 0; i < read.Count; i++)
            {
                if (read[i].Length == 0) continue;
                if (Span(target, read, i) is { } span) matches.Add(new(span.Score, line, i, span.Count));
                // OCR ran two spoken words together ("productdemo").
                else if (target.Count > 1 && Match(joined, read[i]) is { } one) matches.Add(new(one, line, i, 1));
            }
        }
        if (matches.Count == 0) return [];
        var best = matches.Max(m => m.Score);
        return [.. matches.Where(m => m.Score >= best - 1e-9).OrderBy(m => m.Line.Rect[1]).ThenBy(m => m.Left)];
    }

    /// <summary>
    /// "X below Y": of the X found, the nearest one on that side of Y (below: lower down, above: higher
    /// up: the nearest; after: the next in reading order; before: the one just before); the nearest of all
    /// when none is on that side.
    /// </summary>
    private static Found Toward(List<Found> found, Found anchor, TextRelation relation)
    {
        var half = anchor.Line.Rect[3] / 2.0;
        bool SameLine(Found f) => Math.Abs(f.CentreY - anchor.CentreY) < half;
        bool Side(Found f) => relation switch
        {
            TextRelation.Below => f.CentreY > anchor.CentreY + half,
            TextRelation.Above => f.CentreY < anchor.CentreY - half,
            TextRelation.After => SameLine(f) ? f.Left >= anchor.Right : f.CentreY > anchor.CentreY,
            TextRelation.Before => SameLine(f) ? f.Right <= anchor.Left : f.CentreY < anchor.CentreY,
            _ => true,
        };
        double Distance(Found f) => (Math.Abs(f.CentreY - anchor.CentreY) * 4) + Math.Abs(f.CentreX - anchor.CentreX);
        var candidates = found.Where(f => f != anchor).ToList();
        if (candidates.Count == 0) candidates = found;
        var onSide = candidates.Where(Side).ToList();
        if (onSide.Count == 0) return candidates.OrderBy(Distance).First();
        // after / before: the next or the previous one in reading order (the list is in reading order).
        return relation switch
        {
            TextRelation.After => onSide[0],
            TextRelation.Before => onSide[^1],
            _ => onSide.OrderBy(Distance).First(),
        };
    }

    /// <summary>
    /// The line of the text area <paramref name="found"/> is on: 1 for the top OCR line inside
    /// <paramref name="content"/>, counting down by line spacing, so blank lines count too.
    /// </summary>
    private static int LineOf(Found found, IReadOnlyList<SlmTextLine> lines, IReadOnlyList<int>? content)
    {
        var inside = lines.Where(l => content is not { Count: 4 } c
            || (l.Rect[1] + (l.Rect[3] / 2.0) >= c[1] && l.Rect[1] + (l.Rect[3] / 2.0) < c[1] + c[3] && l.Rect[0] < c[0] + c[2] && l.Rect[0] + l.Rect[2] > c[0])).ToList();
        if (inside.Count == 0) return 0;
        var first = inside.OrderBy(l => l.Rect[1]).First();
        var pitch = Pitch(first, inside, first.Rect[3]);
        var firstCentre = first.Rect[1] + (first.Rect[3] / 2.0);
        return (int)Math.Round((found.CentreY - firstCentre) / pitch) + 1;
    }


    /// <summary>The target matched from word <paramref name="from"/> on: the score (1 exact) and how many OCR words it took.</summary>
    private static (double Score, int Count)? Span(List<string> target, List<string> words, int from)
    {
        var total = 0.0;
        var at = from;
        foreach (var t in target)
        {
            while (at < words.Count && words[at].Length == 0) at++; // a word that was only punctuation ("-")
            if (at >= words.Count) return null;
            if (Match(t, words[at]) is not { } score) return null;
            total += score;
            at++;
        }
        return (total / target.Count, at - from);
    }

    /// <summary>1 for the same word; the similarity when fuzzy is allowed and close enough; else null.</summary>
    private static double? Match(string spoken, string read)
    {
        if (spoken == read) return 1;
        // Short words must match exactly ("in" is not "is").
        if (Math.Max(spoken.Length, read.Length) < 4) return null;
        var similarity = LevenshteinControlMatcher.Similarity(spoken, read);
        return similarity >= FuzzyAtLeast ? Math.Min(similarity, 0.999) : null;
    }

    private static (int X, int Y) Place(Request request, SlmTextLine line, int from, int count, IReadOnlyList<SlmTextLine> lines, IReadOnlyList<int>? area)
    {
        var words = line.Words.Skip(from).Take(count).ToList();
        var left = words.Min(w => w.Rect[0]);
        var top = words.Min(w => w.Rect[1]);
        var right = words.Max(w => w.Rect[0] + w.Rect[2]);
        var bottom = words.Max(w => w.Rect[1] + w.Rect[3]);
        var height = Math.Max(line.Rect[3], bottom - top);
        var centreX = (left + right) / 2.0;
        var centreY = (top + bottom) / 2.0;
        var gap = Math.Max(6, height / 2.0);
        double x = centreX, y = centreY;
        switch (request.Relation)
        {
            case TextRelation.After when request.LineEdge:
                x = line.Rect[0] + line.Rect[2] + gap;
                break;
            case TextRelation.After:
            {
                // Another word follows on the line: stay nearer this word's end than the next word's
                // start, so a click puts the caret right after the words.
                var next = line.Words.Skip(from + count).FirstOrDefault();
                x = next is null ? right + gap : right + Math.Min(gap, Math.Max(1, (next.Rect[0] - right) / 3.0));
                break;
            }
            case TextRelation.Before when request.LineEdge:
                x = line.Rect[0] - 3;
                break;
            case TextRelation.Before:
            {
                var previous = from > 0 ? line.Words[from - 1] : null;
                var space = previous is null ? double.MaxValue : left - (previous.Rect[0] + previous.Rect[2]);
                x = left - Math.Min(3, Math.Max(1, space / 3.0));
                break;
            }
            case TextRelation.Below:
                y = centreY + Pitch(line, lines, height);
                break;
            case TextRelation.Above:
                y = centreY - Pitch(line, lines, height);
                break;
        }
        if (area is { Count: 4 })
        {
            x = Math.Clamp(x, area[0] + 1, area[0] + area[2] - 2);
            y = Math.Clamp(y, area[1] + 1, area[1] + area[3] - 2);
        }
        return ((int)Math.Round(x), (int)Math.Round(y));
    }

    /// <summary>
    /// The distance from one line's centre to the next: the smallest gap between this line and an
    /// OCR line just above or below it that overlaps it across, when one is within two line heights;
    /// else one line height plus the space between lines (as the plan had it: bottom + one height).
    /// </summary>
    private static double Pitch(SlmTextLine line, IReadOnlyList<SlmTextLine> lines, double height)
    {
        var centre = line.Rect[1] + (line.Rect[3] / 2.0);
        var near = lines
            .Where(l => l != line && l.Rect[0] < line.Rect[0] + line.Rect[2] + 200 && line.Rect[0] < l.Rect[0] + l.Rect[2] + 200)
            .Select(l => Math.Abs(l.Rect[1] + (l.Rect[3] / 2.0) - centre))
            .Where(d => d >= height * 0.8 && d <= height * 2.2)
            .DefaultIfEmpty(0)
            .Min();
        return near > 0 ? near : height * 1.5;
    }

    /// <summary>Lower case, without punctuation at the edges ("Costs:" -> "costs").</summary>
    public static string Norm(string word) =>
        word.ToLowerInvariant().Trim().Trim(Edge).Replace("’", "'");

    private static readonly char[] Edge = [.. ".,;:!?\"'“”‘’()[]{}<>*-–—_/\\|•·…".ToCharArray()];

    private static List<string> Tokens(string text) =>
        [.. text.ToLowerInvariant().Replace('-', ' ').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(Norm).Where(w => w.Length > 0)];

    /// <summary>The target without the words that say "text" or "a spot" before it, and "please" after.</summary>
    private static List<string> Strip(List<string> tokens)
    {
        var from = 0;
        while (from < tokens.Count && Fillers.Contains(tokens[from])) from++;
        var to = tokens.Count;
        while (to > from && tokens[to - 1] is "please" or "word" or "text") to--;
        return tokens.Skip(from).Take(to - from).ToList();
    }

    /// <summary>The words between the first pair of quotes, and the words with the quote taken out.</summary>
    private static string? Quoted(string words, out string outside)
    {
        outside = words;
        int open = -1;
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i] is not ('"' or '“' or '”')) continue;
            if (open < 0)
            {
                open = i;
                continue;
            }
            var inside = words[(open + 1)..i].Trim();
            if (inside.Length == 0) return null;
            outside = words[..open] + " " + words[(i + 1)..];
            return inside;
        }
        return null;
    }

    private static (string[] Words, TextRelation Relation, bool LineEnd)[] Build(params (string Words, TextRelation Relation, bool LineEnd)[] markers) =>
        [.. markers.Select(m => (m.Words.Split(' '), m.Relation, m.LineEnd)).OrderByDescending(m => m.Item1.Length)];
}
