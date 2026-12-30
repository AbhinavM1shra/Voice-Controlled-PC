using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>What words name by its title: an open window, or tabs of the window in front.</summary>
/// <param name="Window">The window; null for tabs.</param>
/// <param name="Tabs">The tabs whose titles fit best: more than one is a question.</param>
/// <param name="Exact">The words are in the title as heard; otherwise they only come close to it.</param>
public sealed record TitleMatch(OpenWindow? Window, IReadOnlyList<ControlInfo> Tabs, bool Exact);

/// <summary>
/// 28 Dec 2026: "switch to quarterly report" names a window by its title. Both models are shown the titles, and still
/// took "switch to voice click test" for a setting to turn on, or brought up another window of the same app. So the titles
/// of what is open are looked at before the model is asked; words that are in none of them are the model's, as before.
/// </summary>
public static class WindowTitles
{
    private const int Whole = 3, Beginning = 2, Inside = 1, Nowhere = 0;

    /// <summary>Words close to a title have at least this many letters: "note" is not "nose".</summary>
    private const int LongEnough = 8;
    private const double Close = 0.85;

    /// <summary>
    /// "Switch to" and "go back to" take any words of a title. "Show me" and "bring up" are said of much else ("bring up the
    /// menu"), so they need all of a title, or its beginning.
    /// </summary>
    public static TitleMatch? For(CommandPattern pattern, string said, ScreenSnapshot screen)
    {
        var switches = pattern.Prefix[0] is "switch" or "change";
        return Find(said, screen, anyWords: switches || pattern.Prefix[0] is "go" or "return", inFront: switches);
    }

    /// <param name="anyWords">Words from the middle of a title will do.</param>
    /// <param name="inFront">The window in front counts too, when nothing else has the words.</param>
    public static TitleMatch? Find(string said, ScreenSnapshot screen, bool anyWords = true, bool inFront = false)
    {
        var words = Digits(TextNorm.Parts(said));
        if (Look(words, screen, null, anyWords, inFront) is { } found) return found;
        // "bbc news in chrome"
        for (var at = words.Count - 2; at > 0; at--)
        {
            if (words[at] is not ("in" or "on")) continue;
            var app = string.Join(' ', words.Skip(at + 1).SkipWhile(w => w is "the" or "my"));
            return app.Length > 2 && (screen.OpenWindows ?? []).Any(w => IsApp(w, app)) ? Look([.. words.Take(at)], screen, app, anyWords, inFront) : null;
        }
        return null;
    }

    /// <summary>The window behind that <paramref name="heard"/> names in full somewhere in it ("switch to voice click test and click pricing"); null when none, or two.</summary>
    public static OpenWindow? NamedIn(string heard, ScreenSnapshot screen)
    {
        var named = (screen.OpenWindows ?? []).Skip(1).Where(w => Title(w.Title).Count > 1 && Names(heard, w)).ToList();
        var most = named.Select(w => Title(w.Title).Count).DefaultIfEmpty().Max();
        return named.Where(w => Title(w.Title).Count == most).ToList() is [var one] ? one : null;
    }

    /// <summary>All of the window's title is said in <paramref name="heard"/>.</summary>
    public static bool Names(string heard, OpenWindow window) => Title(window.Title) is { Count: > 0 } title && At(title, Digits(TextNorm.Parts(heard))) >= 0;

    /// <summary>The window that <paramref name="name"/> is and nothing else: its title, or a line of the model's list of windows ("Google Chrome (BBC News, hidden)").</summary>
    public static OpenWindow? Listed(string? name, ScreenSnapshot screen)
    {
        if (name is null) return null;
        var words = Digits(TextNorm.Parts(name));
        return (screen.OpenWindows ?? []).FirstOrDefault(w =>
        {
            var title = Title(w.Title);
            var at = title.Count == 0 ? -1 : At(title, words);
            var app = TextNorm.Parts(w.App);
            return at >= 0 && words.Take(at).Concat(words.Skip(at + title.Count)).All(x => app.Contains(x) || x is "hidden" or "window");
        });
    }

    private static TitleMatch? Look(IReadOnlyList<string> said, ScreenSnapshot screen, string? app, bool anyWords, bool inFront)
    {
        var open = screen.OpenWindows ?? [];
        var front = open.Count > 0 ? open[0] : null;
        var tabs = app is not null && (front is null || !IsApp(front, app)) ? []
            : screen.Controls.Where(c => c.ControlType == "TabItem" && c.Enabled && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.SelectionItem) && !IsShown(c, front)).ToList();
        var behind = open.Skip(1).Where(w => app is null || IsApp(w, app)).OrderBy(w => w.Recent ?? int.MaxValue).ToList();

        foreach (var (words, only) in Readings(said))
        {
            if (words.All(Pointing.Contains)) continue; // "the next tab", "the other window"
            int Fits(string title) => Fit(words, Title(title)) is var fit && (fit >= Whole || fit > Nowhere && !Settings.Contains(words[^1]) && (anyWords || fit >= Beginning && string.Concat(words).Length > 4)) ? fit : Nowhere;
            var pressed = only == "window" ? [] : tabs.Select(t => (Tab: t, Fit: Fits(t.Name))).Where(t => t.Fit > Nowhere).ToList();
            var shown = behind.Select(w => (Window: w, Fit: Fits(w.Title))).Where(w => w.Fit > Nowhere).ToList();
            int tab = pressed.Select(t => t.Fit).DefaultIfEmpty().Max(), window = shown.Select(w => w.Fit).DefaultIfEmpty().Max();
            if (tab > Nowhere && (tab >= window || only == "tab")) return new TitleMatch(null, [.. pressed.Where(t => t.Fit == tab).Select(t => t.Tab)], true);
            if (window > Nowhere) return new TitleMatch(shown.First(w => w.Fit == window).Window, [], true);
            if (inFront && front is not null && (app is null || IsApp(front, app)) && Fits(front.Title) > Nowhere) return new TitleMatch(front, [], true);

            var near = tabs.Where(t => only != "window" && Sounds(words, Title(t.Name))).Select(t => new TitleMatch(null, [t], false))
                .Concat(behind.Where(w => Sounds(words, Title(w.Title))).Select(w => new TitleMatch(w, [], false))).ToList();
            if (near.Count == 1 && !Settings.Contains(words[^1])) return near[0];
        }
        return null;
    }

    /// <summary>The words as they are, then without what is not part of a title: "the quarterly report window" is "quarterly report", and only a window.</summary>
    private static IEnumerable<(IReadOnlyList<string> Words, string? Only)> Readings(IReadOnlyList<string> said)
    {
        if (said.Count == 0) yield break;
        var only = said.Count > 1 && said[^1] is "window" or "tab" or "page" ? said[^1] : null;
        yield return (said, null);
        var words = said.Take(said.Count - (only is null ? 0 : 1)).SkipWhile(w => w is "the" or "my" or "that" or "this" or "our" or "a" or "an").ToList();
        if (words.Count > 0 && words.Count < said.Count) yield return (words, only == "page" ? null : only);
    }

    private static int Fit(IReadOnlyList<string> words, IReadOnlyList<string> title)
    {
        if (title.Count == 0) return Nowhere;
        if (string.Concat(words) == string.Concat(title)) return Whole;
        return At(words, title) switch { < 0 => Nowhere, 0 => Beginning, _ => words.Count > 1 || words[0].Length > 2 ? Inside : Nowhere };
    }

    /// <summary>Where <paramref name="words"/> stand one after another in <paramref name="text"/>, or -1.</summary>
    private static int At(IReadOnlyList<string> words, IReadOnlyList<string> text)
    {
        for (var at = 0; at + words.Count <= text.Count; at++)
        {
            if (words.Select((w, i) => text[at + i] == w).All(same => same)) return at;
        }
        return -1;
    }

    /// <summary>Close to the whole title, or to as many of its first words.</summary>
    private static bool Sounds(IReadOnlyList<string> words, IReadOnlyList<string> title)
    {
        var said = string.Concat(words);
        if (said.Length < LongEnough || title.Count == 0) return false;
        return Alike(title) || title.Count > words.Count && Alike([.. title.Take(words.Count)]);

        bool Alike(IReadOnlyList<string> part) => Score.AtLeast(LevenshteinControlMatcher.Similarity(said, string.Concat(part)), Close) && !Contrary.Are(string.Join(' ', words), string.Join(' ', part));
    }

    /// <summary>The words of a title; the last one of a title that was cut ("Quarterly report for the boa…") is none.</summary>
    private static IReadOnlyList<string> Title(string title) =>
        Digits(TextNorm.Parts(title)) is var words && title.EndsWith('…') && words.Count > 1 ? [.. words.SkipLast(1)] : words;

    /// <summary>"chapter three" is "Chapter 3".</summary>
    private static IReadOnlyList<string> Digits(IReadOnlyList<string> words) =>
        [.. words.Select(w => NumberWords.TryParse([w])?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? w)];

    /// <summary>The tab the window in front shows already: its title is the window's.</summary>
    private static bool IsShown(ControlInfo tab, OpenWindow? front)
    {
        var (name, title) = (string.Concat(Title(tab.Name)), string.Concat(Title(front?.Title ?? "")));
        return title.Length > 0 && name.StartsWith(title, StringComparison.Ordinal);
    }

    private static bool IsApp(OpenWindow window, string app) => $" {TextNorm.Simplify(window.App)} ".Contains($" {app} ", StringComparison.Ordinal);

    /// <summary>Words that point at a window or a tab without naming it.</summary>
    private static readonly HashSet<string> Pointing = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "my", "our", "this", "that", "it", "these", "those", "one", "ones", "window", "windows", "tab", "tabs", "page", "app", "application", "program",
        "next", "previous", "prior", "last", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "new", "old", "other", "another", "same", "before", "after",
        "left", "right", "top", "bottom", "back", "here", "there", "number", "open", "current", "all", "both", "different", "thing", "screen", "desktop",
        "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
    };

    /// <summary>"Switch to dark mode", "switch to the other keyboard": what these are said of is no window, unless that is all of its title.</summary>
    internal static readonly HashSet<string> Settings = new(StringComparer.Ordinal)
    {
        "mode", "view", "layout", "theme", "language", "keyboard", "input", "account", "profile", "user", "camera", "microphone", "mic", "speaker", "speakers",
        "headphones", "headset", "network", "wifi", "monitor", "display", "version", "plan",
    };
}
