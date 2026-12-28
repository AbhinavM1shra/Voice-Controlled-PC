using Assistant.Contracts;

namespace Assistant.Act.Platform;

/// <summary>
/// Screen perception, Week 2 (16 Dec 2026): what OCR read, folded into the controls UI Automation
/// gave, so "click &lt;name&gt;", "click 5" and Block 6b see one list. No Windows calls here.
/// <list type="number">
/// <item>UI Automation's controls stay first, with their ids: the numbers the user sees do not move.</item>
/// <item>An unnamed clickable element (an icon button, a custom tile) takes the text OCR read
/// inside it as its name: source "uia_ocr".</item>
/// <item>Text that the control around it is called, or inside a document or text box (content, not
/// UI), is dropped. 28 Dec 2026: a web page is one big document to UI Automation, and so are the Microsoft
/// Store, Teams and the new Outlook, so nearly all they show was dropped ("couldn't find that on the screen", 31
/// times that day); and so was what stood in a control with quite another name.</item>
/// <item>The rest becomes text targets, split where a line has a wide gap ("File  Home  Insert"):
/// source "ocr", clicked by position.</item>
/// </list>
/// </summary>
public static class PerceptionFusion
{
    public const string SourceOcr = "ocr";
    public const string SourceUiaOcr = "uia_ocr";

    /// <summary>A named control bigger than this share of the window (a pane, a group) does not cover the text inside it.</summary>
    public const double CoverMaxShare = 0.40;

    /// <summary>An unnamed element bigger than this share of the window is a container, not a button: not named from its text.</summary>
    public const double NameMaxShare = 0.25;

    /// <summary>Longest name made from OCR text.</summary>
    public const int MaxNameLength = 40;

    /// <summary>Longest text target.</summary>
    public const int MaxTextLength = 60;

    /// <summary>A gap wider than this many line heights splits a line into two targets.</summary>
    public const double SplitGap = 1.2;

    /// <summary>The automation id of a page in Chromium: Chrome, Edge, WebView2, Electron.</summary>
    public const string PageId = "RootWebArea";

    /// <summary>The automation id of a text target inside a page or another control: it can be clicked by its words, and gets no number, or "show numbers" would cover the page.</summary>
    public const string InsideId = "ocr_inside";

    /// <summary>So much alike, two words are one that OCR misread.</summary>
    private const double SameWord = 0.7;

    /// <param name="Controls">The fused list: UI Automation's controls, then the named ones, then text targets.</param>
    /// <param name="Named">Unnamed elements that got a name from OCR.</param>
    /// <param name="Added">Text targets added.</param>
    /// <param name="Covered">OCR words dropped because a named control or a text box already holds them.</param>
    public sealed record Fused(IReadOnlyList<ControlInfo> Controls, int Named, int Added, int Covered);

    public static Fused Fuse(IReadOnlyList<ControlInfo> controls, IReadOnlyList<ControlInfo> unnamed, IReadOnlyList<TextLine> lines, int maxAdded = 150)
    {
        if (lines.Count == 0 || controls.Count == 0) return new Fused(controls, 0, 0, 0);
        var window = controls[0].ControlType == "Window" ? controls[0] : null;
        var windowArea = window is not null && ScreenRect.IsUsable(window.Rect) ? Area(window.Rect) : double.MaxValue;

        var named = controls.Where(c => c != window && c.Name.Length > 0 && ScreenRect.IsUsable(c.Rect)).ToList();
        var boxes = unnamed.Where(c => ScreenRect.IsUsable(c.Rect) && Area(c.Rect) <= windowArea * NameMaxShare).ToList();

        var pages = Pages(named);
        bool IsContent(ControlInfo c) => c.ControlType is "Document" or "Edit" && !pages.Contains(c);

        // Each word: covered (dropped), claimed by an unnamed element, or left for a text target.
        var claims = new Dictionary<ControlInfo, List<(int Line, TextWord Word)>>(ReferenceEqualityComparer.Instance);
        var left = new List<(int Line, IReadOnlyList<TextWord> Words, bool Inside)>(lines.Count);
        var covered = 0;
        for (var li = 0; li < lines.Count; li++)
        {
            var words = lines[li].Words.Where(w => ScreenRect.IsUsable(w.Rect) && w.Text.Any(char.IsLetterOrDigit)).Select(w => (Word: w, Holder: HolderOf(w))).ToList();
            var rest = new List<TextWord>();
            var inside = false;
            // The words that stand side by side in the same control are judged together.
            for (var from = 0; from < words.Count;)
            {
                var holder = words[from].Holder;
                var to = from + 1;
                while (to < words.Count && ReferenceEquals(words[to].Holder, holder)) to++;
                var run = words[from..to].Select(w => w.Word).ToList();
                from = to;
                var fits = holder is not null && Area(holder.Rect) <= windowArea * CoverMaxShare;
                if (holder is not null && (IsContent(holder) || fits && Says(holder.Name, run)))
                {
                    covered += run.Count;
                    continue;
                }
                var isInside = holder is not null && (fits || pages.Contains(holder));
                foreach (var word in run)
                {
                    var (x, y) = ScreenRect.Centre(word.Rect);
                    var box = Smallest(boxes.Where(c => ScreenRect.Contains(c.Rect, x, y)));
                    if (box is not null && (holder is null || Area(box.Rect) < Area(holder.Rect)))
                    {
                        if (!claims.TryGetValue(box, out var list)) claims[box] = list = [];
                        list.Add((li, word));
                        continue;
                    }
                    if (rest.Count > 0 && inside != isInside) Leave();
                    inside = isInside;
                    rest.Add(word);
                }
            }
            Leave();

            void Leave()
            {
                if (rest.Count > 0) left.Add((li, rest, inside));
                rest = [];
            }
        }

        ControlInfo? HolderOf(TextWord word)
        {
            var (x, y) = ScreenRect.Centre(word.Rect);
            return Smallest(named.Where(c => ScreenRect.Contains(c.Rect, x, y)));
        }

        var next = controls.Select(c => Numbering.Number(c.Id)).Append(1).Max() + 1;
        var taken = new HashSet<string>(controls.Select(c => Key(c.Name)).Where(k => k.Length > 0), StringComparer.Ordinal);
        var result = new List<ControlInfo>(controls);

        var namedCount = 0;
        foreach (var box in boxes)
        {
            if (!claims.TryGetValue(box, out var words)) continue;
            var name = Cut(UiText.Clean(string.Join(' ', words.OrderBy(w => w.Line).ThenBy(w => w.Word.Rect[0]).Select(w => w.Word.Text))), MaxNameLength);
            if (!name.Any(char.IsLetterOrDigit)) continue;
            taken.Add(Key(name));
            result.Add(box with
            {
                Id = $"c{next++}",
                Name = name,
                Enabled = true,
                Source = SourceUiaOcr,
                SourceConfidence = Confidence(words.Select(w => w.Word)),
            });
            namedCount++;
        }

        var added = 0;
        foreach (var segment in left.SelectMany(l => Segments(l.Words).Select(s => (l.Line, Words: s, l.Inside)))
                     .OrderBy(s => s.Words[0].Rect[1]).ThenBy(s => s.Words[0].Rect[0]))
        {
            if (added >= maxAdded) break;
            var text = UiText.Clean(string.Join(' ', segment.Words.Select(w => w.Text)));
            if (text.Length > MaxTextLength || text.Count(char.IsLetter) < (segment.Inside ? 3 : 2)) continue; // an icon read as a letter or two
            if (!taken.Add(Key(text))) continue; // UI Automation (or an earlier line) already has this name: no tie to ask about
            result.Add(new ControlInfo($"c{next++}", text, "Text", segment.Inside ? InsideId : "", ScreenRect.Union(segment.Words.Select(w => w.Rect))!, [], true)
            {
                Source = SourceOcr,
                SourceConfidence = Confidence(segment.Words),
            });
            added++;
        }
        return new Fused(result, namedCount, added, covered);
    }

    /// <summary>A line's words split where the gap between two is wider than <see cref="SplitGap"/> line heights.</summary>
    public static IEnumerable<IReadOnlyList<TextWord>> Segments(IReadOnlyList<TextWord> words)
    {
        if (words.Count == 0) yield break;
        var ordered = words.OrderBy(w => w.Rect[0]).ToList();
        var height = ordered.Select(w => w.Rect[3]).OrderBy(h => h).ElementAt(ordered.Count / 2);
        var current = new List<TextWord> { ordered[0] };
        for (var i = 1; i < ordered.Count; i++)
        {
            var prev = ordered[i - 1];
            var gap = ordered[i].Rect[0] - (prev.Rect[0] + prev.Rect[2]);
            if (gap > height * SplitGap)
            {
                yield return current;
                current = [];
            }
            current.Add(ordered[i]);
        }
        yield return current;
    }

    /// <summary>The point to click for a control: the centre of its rect, rounded.</summary>
    public static (int X, int Y) ClickPoint(IReadOnlyList<int> rect)
    {
        var (x, y) = ScreenRect.Centre(rect);
        return ((int)Math.Round(x), (int)Math.Round(y));
    }

    /// <summary>Clicked by position (its rect), not through a UI Automation element: OCR text, or an OCR-named element with no automation id.</summary>
    public static bool ByPosition(ControlInfo control) =>
        control.Source == SourceOcr || (control.Source == SourceUiaOcr && control.AutomationId.Length == 0);

    /// <summary>So many things to click inside a document make it a page of an app, and not a text.</summary>
    private const int ButtonsOfAPage = 5;

    /// <summary>The documents that are pages. A text in Word or Notepad has no buttons in it; its words are the user's, and not to be clicked.</summary>
    private static HashSet<ControlInfo> Pages(IReadOnlyList<ControlInfo> named)
    {
        var clickable = named.Where(c => c.ControlType is not ("Document" or "Edit" or "Window") && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.SelectionItem)).Select(c => ScreenRect.Centre(c.Rect)).ToList();
        return new(named.Where(c => c.ControlType == "Document" && (c.AutomationId == PageId || clickable.Count(p => ScreenRect.Contains(c.Rect, p.X, p.Y)) >= ButtonsOfAPage)), ReferenceEqualityComparer.Instance);
    }

    /// <summary>The control's name says these words, or most of them, give or take what OCR misreads. Then its name finds it.</summary>
    private static bool Says(string name, IReadOnlyList<TextWord> run)
    {
        var names = name.Split([' ', '-', '/', ',', '.', ':', '(', ')', '|', '•', '·', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(Key).Where(k => k.Length > 0).ToList();
        var whole = Key(name);
        var said = run.Select(w => Key(w.Text)).Where(k => k.Length > 0).ToList();
        if (said.Count == 0) return true;
        if (whole.Contains(string.Concat(said), StringComparison.Ordinal)) return true;
        // By letters: "Sign in" is not in "Open in browser" for its "in".
        return said.Where(w => names.Any(n => n == w || Alike(n, w) >= SameWord)).Sum(w => w.Length) * 2 >= said.Sum(w => w.Length);
    }

    /// <summary>1: the same; 0: nothing in common (Levenshtein).</summary>
    private static double Alike(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return 1 - (double)row[b.Length] / Math.Max(1, Math.Max(a.Length, b.Length));
    }

    private static ControlInfo? Smallest(IEnumerable<ControlInfo> candidates) => candidates.MinBy(c => Area(c.Rect));

    private static double Area(IReadOnlyList<int> r) => (double)r[2] * r[3];

    private static double? Confidence(IEnumerable<TextWord> words)
    {
        var all = words.Select(w => w.Confidence).ToList();
        return all.Count > 0 && all.All(c => c is not null) ? Math.Round(all.Average(c => c!.Value), 3) : null;
    }

    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text.LastIndexOf(' ', max);
        return (cut > 0 ? text[..cut] : text[..max]).TrimEnd();
    }

    private static string Key(string name) => new string([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
}

/// <summary>
/// Screen perception, Week 2: when to OCR the window at the start of speech. UI Automation alone is
/// enough for most windows; OCR (100-300 ms on the logs of 16 Dec) runs only when it can add
/// something. Command mode only: dictation never clicks.
/// </summary>
public static class OcrTrigger
{
    public const string Sparse = "sparse";
    public const string Unnamed = "unnamed";
    public const string App = "app";
    public const string SecondChance = "second_chance";
    public const string Asked = "asked";

    /// <summary>Fewer named clickable controls than this (the window not counted): OCR.</summary>
    public const int SparseBelow = 8;

    /// <summary>At least this many clickable elements with no name: OCR, to name them.</summary>
    public const int UnnamedAtLeast = 3;

    /// <summary>Why to OCR this snapshot's window now, or null for no.</summary>
    /// <param name="alwaysFor">Process names (as in focused_app.process, e.g. "foo.exe") always read with OCR.</param>
    public static string? Why(ScreenSnapshot snapshot, int unnamedCount, IReadOnlyCollection<string>? alwaysFor = null,
        int sparseBelow = SparseBelow, int unnamedAtLeast = UnnamedAtLeast)
    {
        if (snapshot.Controls.Count == 0 || snapshot.FocusedApp.Process.Length == 0) return null;
        if (snapshot.Controls.Any(c => c.Source is not null)) return null; // already fused
        if (alwaysFor is not null && alwaysFor.Contains(snapshot.FocusedApp.Process, StringComparer.OrdinalIgnoreCase)) return App;
        // Different ones: a list of twenty "More" says as little about a window as one.
        var named = snapshot.Controls.Skip(1).Where(c => c.Patterns.Count > 0 && c.Name.Length > 0).DistinctBy(c => $"{c.Name}|{c.ControlType}|{c.Landmark}", StringComparer.OrdinalIgnoreCase).Count();
        if (named < sparseBelow) return Sparse;
        if (unnamedCount >= unnamedAtLeast) return Unnamed;
        return null;
    }

    /// <summary>
    /// Week 4: a key for "the same window showing the same controls" (window, rect and every
    /// control's name and rect), so an OCR read can be reused for a snapshot that looks the same.
    /// </summary>
    public static string ScreenKey(nint window, ScreenSnapshot snapshot)
    {
        var hash = new HashCode();
        hash.Add(window);
        foreach (var c in snapshot.Controls)
        {
            if (c.Source is not null) continue;
            hash.Add(c.Name);
            foreach (var v in c.Rect) hash.Add(v);
        }
        return $"{window}:{hash.ToHashCode():x8}";
    }
}
