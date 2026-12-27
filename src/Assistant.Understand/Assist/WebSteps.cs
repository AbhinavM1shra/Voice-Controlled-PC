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
        return BrowserFirst(Sent(steps, said, screen), said, screen);
    }

    private static bool IsBrowser(ScreenSnapshot screen) =>
        DictationMode.Browsers.Contains(System.IO.Path.GetFileNameWithoutExtension(screen.FocusedApp.Process)) || SlmPlanner.AddressBar(screen) is not null;

    /// <summary>A search box of the page or the app itself: "Address and search bar" is the browser's.</summary>
    private static bool HasOwnSearch(ScreenSnapshot screen) => SlmPlanner.SearchBox(screen) is { } box && !TextNorm.Parts(box.Name).Contains("address");

    /// <summary>The words that were to be searched for are typed last, and nothing sends them.</summary>
    private static IReadOnlyList<PlannedStep> Sent(IReadOnlyList<PlannedStep> steps, IReadOnlyList<string> said, ScreenSnapshot screen)
    {
        if (steps[^1].Tool != SlmPlanner.TypeText || steps[^1].Text("text") is not { } words) return steps;
        var asks = said.Contains("search") || said.Contains("google") || Follows(said, "look", "up");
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
        var browser = named ?? screen.OpenApps?.FirstOrDefault(a => TextNorm.Parts(a).Any(Named.Contains));
        if (browser is null) return steps; // none is open, and none was named: it says that there is no browser
        SlmRepairs.Hit("another app is in front: the browser first");
        return [new PlannedStep(SlmPlanner.OpenApp, new JsonObject { ["app"] = browser }), .. steps];
    }
}
