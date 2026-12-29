using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// What is done on a page that has just opened, for any website (29 Dec 2026). (1) A site said without its ending ("open google maps") is typed as it was said, and
/// often the results of a search engine come: then the result whose own address is that name is opened. (2) A page without a search box has a button that
/// opens one (GitHub, BBC): then that is pressed first. (3) It has neither: the web is searched, on that site only.
/// </summary>
public static partial class SitePages
{
    /// <summary>On a search_page step: the button for it was pressed already.</summary>
    public const string OpenedArg = "search_opened";

    [GeneratedRegex(@"https?://(?<host>[^\s/›]+)(?<path>(?:\s*[›/]\s*[^\s›/]+)*)", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    private static readonly HashSet<string> OtherSearch = new(StringComparer.Ordinal)
    {
        "tab", "tabs", "voice", "image", "filter", "filters", "clear", "close", "recent", "history", "settings", "results", "options", "advanced", "tools", "labs", "saved", "delete", "remove",
    };

    /// <summary>The site itself among the results: the first link whose address is <paramref name="name"/> ("maps.google.com" for "google maps"). Null: there is none.</summary>
    public static ControlInfo? LinkTo(string name, ScreenSnapshot screen)
    {
        var said = TextNorm.Parts(name);
        if (said.Count is 0 or > 4) return null;
        var one = string.Concat(said);
        return screen.Controls
            .Where(c => c.Enabled && c.ControlType == "Hyperlink" && c.Landmark is null or "content" && c.Rect is [_, _, > 0, > 0] && c.Patterns.Contains(ControlPattern.Invoke))
            .Where(c => Address().Match(c.Name) is { Success: true } at && Names(at.Groups["host"].Value, at.Groups["path"].Value))
            .OrderBy(c => c.Rect[1])
            .FirstOrDefault();

        bool Names(string host, string path)
        {
            var labels = SlmPlanner.SiteNames(host);
            if (labels.Any(l => l == one)) return true;
            var all = labels.Concat(TextNorm.Parts(path)).ToHashSet(StringComparer.Ordinal);
            return said.Count > 1 && said.All(all.Contains) && all.Count <= said.Count + 1;
        }
    }

    /// <summary>The page lists what a search engine found: the engines all write it in the title.</summary>
    public static bool IsResults(ScreenSnapshot screen) =>
        screen.FocusedApp.WindowTitle.Split(" - ") is { Length: > 1 } parts && parts.Skip(1).Any(p => TextNorm.Parts(p).Contains("search"));

    /// <summary>The button or link that opens the page's search. Null: there is none.</summary>
    public static ControlInfo? SearchButton(ScreenSnapshot screen) => screen.Controls
        .Where(c => c.Enabled && c.ControlType is "Button" or "Hyperlink" && c.Rect is [_, _, > 0, > 0] && c.Landmark is not ("title_bar" or "menu")
            && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.ExpandCollapse))
        .Select(c => (Control: c, Words: TextNorm.Parts(c.Name)))
        .Where(x => x.Words.Count is > 0 and <= 9 && x.Words.Contains("search") && !x.Words.Any(OtherSearch.Contains))
        .OrderBy(x => x.Control.Rect[1]).ThenBy(x => x.Words.Count)
        .Select(x => x.Control)
        .FirstOrDefault();

    /// <summary>On a click: another page comes, and what follows is for that one.</summary>
    public const string LeavesArg = "leaves_page";

    /// <summary>A press of exactly this control.</summary>
    public static PlannedStep Press(ControlInfo control, bool leaves = false)
    {
        var args = new JsonObject { ["name"] = control.Name, [SlmPlanner.ScreenControlArg] = control.Id };
        if (leaves) args[LeavesArg] = true;
        return new(SlmPlanner.Click, args);
    }

    /// <summary>The search button, then the search in what it opens.</summary>
    public static IReadOnlyList<PlannedStep> OpenSearch(ControlInfo button, PlannedStep search)
    {
        var args = (JsonObject)search.Args.DeepClone();
        args[OpenedArg] = true;
        return [Press(button), new PlannedStep(SlmPlanner.SearchPage, args)];
    }

    /// <summary>The same words for the search engine of the browser, only on <paramref name="site"/> ("bbc.com", or a name as it was said).</summary>
    public static IReadOnlyList<PlannedStep> WebSearch(string query, string site) =>
    [
        new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "ctrl+l" }),
        new(SlmPlanner.TypeText, new JsonObject { ["text"] = SlmPlanner.IsWebAddress(site) ? $"{query} site:{Host(site)}" : $"{query} {site}" }),
        new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "enter" }),
    ];

    private static string Host(string address)
    {
        var at = address.IndexOf("://", StringComparison.Ordinal);
        var rest = at < 0 ? address : address[(at + 3)..];
        rest = rest.Split('/', '?', '#')[0];
        return rest.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? rest[4..] : rest;
    }
}
