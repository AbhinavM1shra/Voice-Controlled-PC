using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// 28 Dec 2026: "open a new tab and search for cat videos", said while the window in front is no browser. The plan was
/// Ctrl+T and the words, so no tab opened and the words were typed into that window. Here the browser goes first, one new
/// tab is opened once, and words for the address bar get the Enter that the model often leaves out.
/// </summary>
public static class NewTab
{
    /// <summary>What people and Windows call the browsers, the likelier one first.</summary>
    private static readonly string[] Names =
    [
        "google chrome", "chrome", "microsoft edge", "edge", "mozilla firefox", "firefox", "brave", "brave browser", "opera", "vivaldi",
    ];

    public static bool IsBrowser(string app) => Names.Contains(TextNorm.Simplify(app));

    /// <summary>"Browser" in a plan's open_app: no app has that name.</summary>
    public static bool IsAnyBrowser(string app) => TextNorm.Simplify(app) is "browser" or "web browser" or "internet browser" or "internet";

    public static bool InBrowser(ScreenSnapshot screen) => DictationMode.Browsers.Contains(Process(screen));

    /// <summary>The browser called <paramref name="name"/> ("microsoft edge") is in front.</summary>
    public static bool InBrowser(ScreenSnapshot screen, string name) =>
        InBrowser(screen) && TextNorm.Parts(TextNorm.Simplify(name)) is var said && (Process(screen).ToLowerInvariant() is "msedge" ? said.Contains("edge") : said.Contains(Process(screen).ToLowerInvariant()));

    /// <summary>A console is in front, this app's own or another: it has no search and no pages.</summary>
    public static bool InTerminal(ScreenSnapshot screen) => Terminals.Contains(Process(screen));

    /// <summary>29 Dec 2026: in a console Ctrl+C with nothing selected ends the program that runs there, and copies nothing.</summary>
    internal static string CopyKeys(ScreenSnapshot screen) => InTerminal(screen) || screen.FocusedField?.Kind == FieldKind.Terminal ? "ctrl+shift+c" : "ctrl+c";

    /// <summary>Said when the program in the console is to end: "press control c", "stop it".</summary>
    private static readonly HashSet<string> Ends = new(StringComparer.Ordinal) { "control", "ctrl", "interrupt", "stop", "cancel", "kill", "end", "quit", "abort", "terminate", "break", "exit" };

    /// <param name="installed">The installed apps' names (UnderstandConfig.InstalledApps); empty when they are not known.</param>
    public static IReadOnlyList<PlannedStep> Fix(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot screen, IReadOnlySet<string> installed)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(heard));
        if (CopyKeys(screen) != "ctrl+c" && !words.Any(Ends.Contains) && steps.TakeWhile(s => s.Tool is not (SlmPlanner.OpenApp or SlmPlanner.SwitchApp)).Any(s => Keys(s) == "ctrl+c"))
        {
            SlmRepairs.Hit("terminal: copied without ending the program");
            var opens = steps.ToList().FindIndex(s => s.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp);
            steps = [.. steps.Select((s, i) => Keys(s) == "ctrl+c" && (opens < 0 || i < opens) ? Press(CopyKeys(screen)) : s)];
        }
        steps = Searched(steps, words, screen);
        var at = steps.ToList().FindIndex(GoesToAddressBar);
        if (at < 0) return steps;
        var result = steps.ToList();
        if (at + 1 < result.Count && Keys(result[at]) == "ctrl+t" && Keys(result[at + 1]) == "ctrl+t" && words.Count(w => w == "tab") == 1 && !words.Contains("tabs"))
        {
            SlmRepairs.Hit("new tab: asked for one, opened once");
            result.RemoveAt(at + 1);
        }
        var web = words.Any(WebWords.Contains) || result.Skip(at + 1).Any(s => TypedText(s) is { } text && LooksLikeAddress(text));
        var front = TextNorm.Parts(TextNorm.Simplify(screen.FocusedApp.Name));
        if (at == 0 && !InBrowser(screen) && !words.Any(w => w.Length > 2 && front.Contains(w)) && (web || Keys(result[0]) == "ctrl+t" && !HasTabs(screen)))
        {
            SlmRepairs.Hit("new tab: the browser first");
            result.Insert(0, new PlannedStep(SlmPlanner.OpenApp, new JsonObject { ["app"] = Browser(heard, screen, installed) }));
            at = 1;
        }
        var inBrowser = at == 0 ? InBrowser(screen) : result.Take(at).LastOrDefault(s => s.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp) is { } opened ? IsBrowser(opened.Text("app") ?? "") : InBrowser(screen);
        if (inBrowser && result.Count > at + 1 && TypedText(result[at + 1]) is { } typed && !typed.Contains('\n') && !OnlyTyped(words) && (result.Count == at + 2 || Keys(result[at + 2]) != "enter"))
        {
            // Also with more to come: "youtube" was typed, and then the music was to play (29 Dec 2026).
            SlmRepairs.Hit("new tab: enter after the words");
            result.Insert(at + 2, Press("enter"));
        }
        return result;
    }

    /// <summary>
    /// "Search for ..." as the model writes it, made whole: Ctrl+Shift+T, a console's own new tab, is no place to search; the
    /// browser it opened needs a new tab before the words; and a window's search box needs a click first and Enter last.
    /// </summary>
    private static IReadOnlyList<PlannedStep> Searched(IReadOnlyList<PlannedStep> steps, IReadOnlyList<string> words, ScreenSnapshot screen)
    {
        if (OnlyTyped(words) || !words.Any(w => w is "search" or "google" or "look")) return steps;
        var result = steps.ToList();
        if (InTerminal(screen) && result.Count > 1 && Keys(result[0]) == "ctrl+shift+t" && TypedText(result[1]) is not null)
        {
            SlmRepairs.Hit("search: a tab of the browser, not of the console");
            result[0] = Press("ctrl+t");
        }
        if (result.FindIndex(s => TypedText(s) is not null) is >= 0 and var typed && TypedText(result[typed])!.Trim() is { Length: > 0 } text && !text.Contains('\n'))
        {
            var before = typed == 0 ? null : result[typed - 1];
            if (Request.Match(text) is { Success: true } request && (before is null ? InBrowser(screen) : ForSearching(before)))
            {
                SlmRepairs.Hit("search: the words to look for, not \"search for\"");
                result[typed] = result[typed] with { Args = new JsonObject { ["text"] = text[request.Length..] } };
            }
            if (before?.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp && IsBrowser(before.Text("app") ?? ""))
            {
                SlmRepairs.Hit("search: in a new tab of the browser");
                result.Insert(typed, Press("ctrl+t"));
            }
            else if (EnterSearches.Contains(Process(screen)) && typed == result.Count - 1)
            {
                var box = typed > 0 ? null : screen.Controls.FirstOrDefault(c => c.Enabled && c.ControlType is "Edit" or "ComboBox" && IsSearchBox(c.Name) && !c.Name.StartsWith("Address", StringComparison.OrdinalIgnoreCase));
                if (box is not null) result.Insert(0, new PlannedStep(SlmPlanner.Click, new JsonObject { ["name"] = box.Name }));
                if (box is not null || before is not null && (before.Tool is SlmPlanner.Click or SlmPlanner.FocusField && IsSearchBox(before.Text("name") ?? "") || Keys(before) is "ctrl+f" or "ctrl+e"))
                {
                    SlmRepairs.Hit("search: enter after the words in a search box");
                    result.Add(Press("enter"));
                }
            }
        }
        return result;
    }

    /// <summary>"Open a new tab, and in it search for some music": the model typed all of "search for some music".</summary>
    private static readonly Regex Request = new("^(?:search(?: up)?(?: (?:google|the web|the internet|online))? for|google(?: search)? for|look up|look for) (?=\\S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>After this step words are typed to be looked up: the address bar, a browser just opened, a search box.</summary>
    private static bool ForSearching(PlannedStep step) =>
        GoesToAddressBar(step) || Keys(step) is "ctrl+f" or "ctrl+e" or "ctrl+shift+t"
        || step.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp && IsBrowser(step.Text("app") ?? "")
        || step.Tool is SlmPlanner.Click or SlmPlanner.FocusField && IsSearchBox(step.Text("name") ?? "");

    /// <summary>Windows whose search box waits for Enter. Elsewhere it lists what fits while one types, and Enter opens the first of it.</summary>
    internal static readonly HashSet<string> EnterSearches = new(DictationMode.Browsers, StringComparer.OrdinalIgnoreCase) { "explorer", "OUTLOOK", "olk", "ms-teams", "WinStore.App", "SystemSettings", "ApplicationFrameHost" };

    private static bool IsSearchBox(string name) => TextNorm.Parts(name).Contains("search");

    /// <summary>"Type" and "write" ask for the words and no more.</summary>
    private static bool OnlyTyped(IReadOnlyList<string> words) => words.Any(w => w is "type" or "write" or "put" or "paste");

    private static PlannedStep Press(string keys) => new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = keys });

    /// <summary>Words that mean the web, whatever is in front.</summary>
    private static readonly HashSet<string> WebWords = new(StringComparer.Ordinal) { "search", "google", "browser", "browse", "web", "website", "internet", "online" };

    /// <summary>The browser the words name, the one used last, or one that is installed.</summary>
    internal static string Browser(string heard, ScreenSnapshot screen, IReadOnlySet<string> installed)
    {
        var said = $" {TextNorm.Simplify(heard)} ";
        return Names.FirstOrDefault(n => said.Contains($" {n} ", StringComparison.Ordinal))
            ?? (screen.OpenWindows ?? []).Where(w => IsBrowser(w.App)).OrderBy(w => w.Recent ?? int.MaxValue).Select(w => w.App).FirstOrDefault()
            ?? Names.FirstOrDefault(installed.Contains)
            ?? Names[0];
    }

    /// <summary>The window has tabs of its own that Ctrl+T adds to. Not in a terminal or a code editor, where it does something else.</summary>
    private static bool HasTabs(ScreenSnapshot screen) =>
        screen.Controls.Any(c => c.ControlType == "TabItem") && !OtherCtrlT.Contains(Process(screen));

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase) { "windowsterminal", "cmd", "powershell", "pwsh", "conhost", "openconsole" };

    /// <summary>The tabs of Word and its like are those of the ribbon, and Ctrl+T moves the text there.</summary>
    private static readonly HashSet<string> OtherCtrlT = new(Terminals, StringComparer.OrdinalIgnoreCase) { "code", "devenv", "winword", "excel", "powerpnt", "outlook", "olk", "mspaint", "SystemSettings" };

    internal static string Process(ScreenSnapshot screen) => DictationYaml.Process(screen.FocusedApp.Process);

    private static bool GoesToAddressBar(PlannedStep step) => Keys(step) is "ctrl+t" or "ctrl+l";

    private static string? Keys(PlannedStep step) =>
        step.Tool == SlmPlanner.PressKeys && SlmPlanner.Times(step) is null or 1 && SlmPlanner.Keys(step.Text("keys")) is { } keys ? string.Join('+', keys) : null;

    private static string? TypedText(PlannedStep step) => step.Tool == SlmPlanner.TypeText ? step.Text("text") : null;

    /// <summary>"youtube.com", "github.com/abc": no spaces, and letters on both sides of a dot.</summary>
    private static bool LooksLikeAddress(string text) =>
        !text.Contains(' ') && text.IndexOf('.') is > 0 and var dot && dot + 1 < text.Length && char.IsLetter(text[dot + 1]);
}
