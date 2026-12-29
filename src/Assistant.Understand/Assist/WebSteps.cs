using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// What a plan for the web can lack (27 Dec 2026). (1) A search that was typed and not sent: "search for ..." came back as a key and the words, without
/// Enter, and nothing was searched. Where the page in front has a search box of its own, that is the one that is used. (2) A plan for the browser while
/// another app is in front: it began with a new tab in that app. Then the browser comes first.
/// </summary>
public static class WebSteps
{
    private static readonly HashSet<string> Named = new(StringComparer.Ordinal) { "chrome", "edge", "firefox", "brave", "opera", "vivaldi" };

    /// <summary>In a browser these put the cursor into the address bar, which searches, too.</summary>
    private static readonly HashSet<string> ToAddressBar = new(StringComparer.Ordinal) { "ctrl+l", "ctrl+t", "ctrl+k", "ctrl+e", "alt+d", "f6" };

    public static IReadOnlyList<PlannedStep> Complete(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot screen)
    {
        if (steps.Count == 0) return steps;
        var said = TextNorm.Parts(heard);
        return BrowserFirst(OneSearch(Sent(steps, said, screen), said), said, screen);
    }

    /// <summary>A browser that is open, by the name its windows have; null: none.</summary>
    internal static string? OpenBrowser(ScreenSnapshot screen) => screen.OpenApps?.FirstOrDefault(a => TextNorm.Parts(a).Any(Named.Contains));

    /// <summary>The browser chosen in Windows, for a website while none is open (29 Dec 2026); the host sets it.</summary>
    public static Func<string?>? DefaultBrowser { get; set; }

    internal static bool IsBrowser(ScreenSnapshot screen) =>
        DictationMode.Browsers.Contains(System.IO.Path.GetFileNameWithoutExtension(screen.FocusedApp.Process)) || SlmPlanner.AddressBar(screen) is not null;

    /// <summary>A search box of the page or the app itself: "Address and search bar" is the browser's.</summary>
    private static bool HasOwnSearch(ScreenSnapshot screen) => SlmPlanner.SearchBox(screen) is { } box && !TextNorm.Parts(box.Name).Contains("address");

    private static readonly HashSet<string> Between = new(StringComparer.Ordinal) { "in", "of", "at", "the", "from", "to", "near", "like" };

    /// <summary>
    /// "Look up the weather in Mumbai tomorrow" came back as the website "weather" and a search for "mumbai tomorrow" (29 Dec 2026). When a name without an ending and
    /// the words searched for were said as one, they are one search.
    /// </summary>
    private static IReadOnlyList<PlannedStep> OneSearch(IReadOnlyList<PlannedStep> steps, IReadOnlyList<string> said)
    {
        if (steps is not [{ Tool: SlmPlanner.GoToWebsite } site, { Tool: SlmPlanner.SearchPage } search] || site.Text("address") is not { } name || SlmPlanner.IsWebAddress(name)) return steps;
        var (first, last) = (TextNorm.Parts(name), TextNorm.Parts(search.Text("query") ?? ""));
        var from = PlaceOf(first, said, 0);
        if (first.Count == 0 || last.Count == 0 || from < 0 || PlaceOf(last, said, from + first.Count) is not (>= 0 and var then)) return steps;
        var words = said.Skip(from + first.Count).Take(then - from - first.Count).ToList();
        if (words.Count > 3 || !words.All(Between.Contains)) return steps;
        SlmRepairs.Hit("a website and a search that were said as one: one search");
        return
        [
            new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "ctrl+l" }),
            new(SlmPlanner.TypeText, new JsonObject { ["text"] = string.Join(' ', said.Skip(from).Take(then + last.Count - from)) }),
            new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "enter" }),
        ];
    }

    private static int PlaceOf(IReadOnlyList<string> words, IReadOnlyList<string> said, int start)
    {
        for (var i = start; words.Count > 0 && i + words.Count <= said.Count; i++)
            if (Enumerable.Range(0, words.Count).All(k => said[i + k] == words[k])) return i;
        return -1;
    }

    /// <summary>The words that were to be searched for are typed last, and nothing sends them.</summary>
    private static IReadOnlyList<PlannedStep> Sent(IReadOnlyList<PlannedStep> steps, IReadOnlyList<string> said, ScreenSnapshot screen)
    {
        var asks = said.Contains("search") || said.Contains("google") || Follows(said, "look", "up");
        // Right after a website: its search box. Wikipedia's front page has the cursor in it already, and the words stood there unsent (29 Dec 2026).
        var ends = steps.Count > 2 && steps[^1].Tool == SlmPlanner.PressKeys && SlmPlanner.Keys(steps[^1].Text("keys")) is ["enter"] ? 1 : 0;
        var at = steps.Count - ends - 1;
        if (asks && at >= 1 && steps[at] is { Tool: SlmPlanner.TypeText } typed && (steps[at - 1].Tool == SlmPlanner.GoToWebsite || SlmPlanner.GoesToWebsite(steps, at - 3)) && typed.Text("text") is { } wanted)
        {
            SlmRepairs.Hit("search typed on a website just opened: its search box");
            return [.. steps.Take(at), new PlannedStep(SlmPlanner.SearchPage, new JsonObject { ["query"] = wanted })];
        }
        if (steps[^1].Tool != SlmPlanner.TypeText || steps[^1].Text("text") is not { } words) return steps;
        // "Type search in the box": then it is text.
        if (!asks || said.Any(w => w is "type" or "write" or "dictate")) return steps;
        var before = steps.Count > 1 ? steps[^2] : null;
        var keys = before?.Tool == SlmPlanner.PressKeys && SlmPlanner.Keys(before.Text("keys")) is { } pressed ? string.Join('+', pressed) : null;
        var finds = keys is "ctrl+f" or "f3";
        // On the page itself it is found while it is typed.
        if (finds && said.Any(w => w is "page" or "find" or "document" or "file")) return steps;
        var ownBox = steps.Count == 2 && keys is not null && (finds || ToAddressBar.Contains(keys) && keys != "ctrl+t") && IsBrowser(screen) && HasOwnSearch(screen)
            && !said.Any(w => w is "google" or "web" or "internet" or "online");
        if (ownBox)
        {
            SlmRepairs.Hit("search typed elsewhere: the page's own search box");
            return [new PlannedStep(SlmPlanner.SearchPage, new JsonObject { ["query"] = words })];
        }
        var inSearch = keys is not null ? ToAddressBar.Contains(keys)
            : before is null ? IsSearch(screen.FocusedField?.Name)
            : before.Tool is SlmPlanner.FocusField or SlmPlanner.Click or SlmPlanner.UiInvoke && IsSearch(before.Text("name") ?? before.Text("target"));
        if (!inSearch) return steps;
        SlmRepairs.Hit("search typed and not sent: Enter added");
        return [.. steps, new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "enter" })];
    }

    private static bool IsSearch(string? name) => name is not null && TextNorm.Parts(name).Contains("search");

    private static bool Follows(IReadOnlyList<string> said, string first, string second) =>
        Enumerable.Range(0, Math.Max(0, said.Count - 1)).Any(i => said[i] == first && said[i + 1] == second);

    private static IReadOnlyList<PlannedStep> BrowserFirst(IReadOnlyList<PlannedStep> steps, IReadOnlyList<string> said, ScreenSnapshot screen)
    {
        if (IsBrowser(screen)) return steps;
        var first = steps[0];
        var keys = first.Tool == SlmPlanner.PressKeys && SlmPlanner.Keys(first.Text("keys")) is { } pressed ? string.Join('+', pressed) : null;
        var named = said.FirstOrDefault(Named.Contains);
        // A website is only in a browser. A new tab or "go to the address" can be meant for the app in front, unless a browser was named or an address follows;
        // and an app with a search box of its own is searched there.
        var isWeb = first.Tool == SlmPlanner.GoToWebsite || SlmPlanner.GoesToWebsite(steps, 0)
            || first.Tool == SlmPlanner.SearchPage && !HasOwnSearch(screen)
            || keys is "ctrl+t" or "ctrl+l" or "ctrl+n" && (named is not null || said.Contains("browser") || steps.Skip(1).Any(s => s.Tool is SlmPlanner.GoToWebsite or SlmPlanner.SearchPage) || SlmPlanner.GoesToWebsite(steps, 1));
        if (!isWeb) return steps;
        var browser = named ?? OpenBrowser(screen) ?? DefaultBrowser?.Invoke();
        if (browser is null) return steps; // it says that there is no browser
        SlmRepairs.Hit("another app is in front: the browser first");
        return [new PlannedStep(SlmPlanner.OpenApp, new JsonObject { ["app"] = browser }), .. steps];
    }
}
