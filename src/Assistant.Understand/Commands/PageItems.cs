using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>
/// "Open the first video", "the second one" (29 Dec 2026: the model pressed YouTube's "Videos" filter, and on GitHub nothing was found). What a page is there for
/// is a row of things that look alike: they begin at the same left edge with letters of the same height, or they are tiles of the same size. Of all such rows the
/// one with the longest names is it; menus and tags have short ones, and a menu stands at the edge. No website is known here.
/// </summary>
public static class PageItems
{
    private static readonly Dictionary<string, int> Places = new(StringComparer.Ordinal)
    {
        ["first"] = 1, ["1st"] = 1, ["top"] = 1, ["second"] = 2, ["2nd"] = 2, ["third"] = 3, ["3rd"] = 3, ["fourth"] = 4, ["4th"] = 4, ["fifth"] = 5, ["5th"] = 5,
        ["sixth"] = 6, ["6th"] = 6, ["seventh"] = 7, ["7th"] = 7, ["eighth"] = 8, ["8th"] = 8, ["last"] = -1,
    };

    /// <summary>What may stand before it: the wish to have it open.</summary>
    private static readonly HashSet<string> Before = new(StringComparer.Ordinal)
    {
        "open", "click", "press", "tap", "play", "show", "watch", "select", "choose", "pick", "take", "start", "read", "see", "view", "go", "to", "on", "me", "the", "please", "now", "up", "bring", "i", "want", "then", "and",
    };

    /// <summary>Parts of a text or of the program: "the first line", "the last tab" are no things of a page.</summary>
    private static readonly HashSet<string> NoThings = new(StringComparer.Ordinal)
    {
        "tab", "tabs", "page", "pages", "line", "lines", "word", "words", "paragraph", "sentence", "letter", "character", "cell", "row", "column", "sheet", "slide", "window", "windows", "app", "name", "field",
        "box", "step", "time", "thing", "day", "week", "month", "year", "command", "text", "line",
    };

    /// <summary>Which one was asked for, when nothing else was: 1 is the first, -1 the last. 0: something else was said.</summary>
    public static int Asked(IReadOnlyList<string> words)
    {
        var at = 0;
        while (at < words.Count && Before.Contains(words[at])) at++;
        if (at >= words.Count || !Places.TryGetValue(words[at], out var place)) return 0;
        var what = words.Skip(at + 1).Where(w => w is not ("please" or "now" or "of" or "them" or "these" or "on" or "the" or "list" or "here")).ToList();
        // "The first video", "the second search result"; "top" and "last" alone say too little.
        if (what.Count > 2 || what.Any(NoThings.Contains) || what.Count == 0 && words[at] is "top" or "last") return 0;
        return place;
    }

    public static int Asked(string words) => Asked(TextNorm.Parts(TextNorm.Simplify(words)));

    /// <summary>The first (1), the second (2), the last (-1) of what the page shows; null: it shows no such row, or a shorter one.</summary>
    public static ControlInfo? Nth(ScreenSnapshot screen, int place)
    {
        var items = Of(screen);
        var at = place < 0 ? items.Count + place : place - 1;
        return at >= 0 && at < items.Count ? items[at] : null;
    }

    /// <summary>The things of the page in the order they are read, top to bottom.</summary>
    public static IReadOnlyList<ControlInfo> Of(ScreenSnapshot screen)
    {
        // Videos say how long they are (Abhinav, 29 Dec 2026), and that tells them better than their place: the picture beside a title is a link, too.
        if (Assist.PlainWords.VideosOn(screen) is { Count: > 1 } videos) return videos;
        // In a program the buttons are its own: "open the first one" pressed "Increase Font Size" in Word (30 Dec 2026).
        var onPage = Assist.NewTab.InBrowser(screen);
        var things = screen.Controls.Where(c => IsThing(c) && (onPage || c.ControlType != "Button" || c.Landmark == "content")).GroupBy(c => (c.Rect[0], c.Rect[1])).Select(g => g.First()).ToList();
        // What a search engine found has its address in its name; the cards next to it have none.
        var found = things.Where(c => c.Name.Contains("https://", StringComparison.Ordinal) || c.Name.Contains("http://", StringComparison.Ordinal)).OrderBy(c => c.Rect[1]).ToList();
        if (found.Count > 0) return found;
        // A search engine whose page begins with an answer of its own: a link in there is no result ("open the first result" pressed "Jaipur" in it, 29 Dec 2026).
        if (screen.FocusedApp.WindowTitle.Split(" - ") is { Length: >= 3 } title && TextNorm.Parts(title[^2]).Contains("search")) return [];
        var width = things.Count == 0 ? 0 : screen.Controls.Where(c => c.Rect is { Count: 4 }).Max(c => c.Rect[0] + c.Rect[2]);
        var best = new List<ControlInfo>();
        var most = 0;
        foreach (var one in things)
        {
            var row = things.Where(c => Alike(one, c)).ToList();
            if (row.Count < 2 || IsMenu(row, width)) continue;
            // Four of them say as much as twenty.
            var says = Math.Min(row.Count, 4) * NameLength(row);
            if (says > most) (best, most) = (row, says);
        }
        if (most >= 30) return [.. best.OrderBy(c => c.Rect[1] / 24).ThenBy(c => c.Rect[0])];
        // One alone, with room for no other on the screen: a video with its large picture.
        var alone = things.Where(c => c.ControlType is "Hyperlink" or "ListItem" && c.Name.Trim().Length >= 20 && c.Rect[0] + c.Rect[2] > width / 5).OrderBy(c => c.Rect[1]).Take(1).ToList();
        return alone;
    }

    private static int NameLength(List<ControlInfo> row) => row.Select(c => Math.Min(c.Name.Trim().Length, 80)).Order().ElementAt(row.Count / 2);

    /// <summary>A column of five or more in the left or right fifth of the window.</summary>
    private static bool IsMenu(List<ControlInfo> row, int width) =>
        row.Count >= 5 && (row.Max(c => c.Rect[0] + c.Rect[2]) <= width / 5 || row.Min(c => c.Rect[0]) >= width * 4 / 5);

    private static bool IsThing(ControlInfo c) =>
        c.Enabled && c.Rect is { Count: 4 } && c.Rect[2] >= 40 && c.Rect[3] >= 14 && c.Landmark is null or "content" && c.Rect is { Count: 4 }
        && c.ControlType is "Hyperlink" or "ListItem" or "Button" or "DataItem" && c.Name.Trim().Length >= 8
        && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.SelectionItem)
        // The picture of a channel or a person has a name much longer than there is room for.
        && !(c.Rect[2] < c.Rect[3] * 1.6 && c.Rect[2] < 120);

    /// <summary>The same left edge and letters of the same height (a name can take two lines), or the same size.</summary>
    private static bool Alike(ControlInfo a, ControlInfo b)
    {
        if (a.ControlType != b.ControlType) return false;
        if (Math.Abs(a.Rect[2] - b.Rect[2]) <= 3 && Math.Abs(a.Rect[3] - b.Rect[3]) <= 3 && a.Rect[2] >= 150) return true;
        if (Math.Abs(a.Rect[0] - b.Rect[0]) > 3) return false;
        var (low, high) = a.Rect[3] <= b.Rect[3] ? (a.Rect[3], b.Rect[3]) : (b.Rect[3], a.Rect[3]);
        return Math.Abs(high - low) <= 3 || Math.Abs(high - low * 2) <= 5;
    }
}
