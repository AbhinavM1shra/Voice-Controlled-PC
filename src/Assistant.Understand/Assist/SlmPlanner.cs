using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// One step of a plan as the model gave it: a step tool and its arguments. Controls are named,
/// not numbered: the name is matched against the window in front when the step runs, not when
/// the plan was made (third field run, 10 Dec 2026: ids from the old window pointed at the wrong app).
/// </summary>
public sealed record PlannedStep(string Tool, JsonObject Args)
{
    public string? Text(string key) =>
        Args[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;

    public int? Number(string key) => Args[key] switch
    {
        JsonValue v when v.TryGetValue<int>(out var i) => i,
        JsonValue v when v.TryGetValue<double>(out var d) => (int)Math.Round(d),
        JsonValue v when v.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) => p,
        _ => null,
    };
}

/// <summary>A step bound to the screen it runs on: what Block 10 is sent.</summary>
public sealed record BoundStep(IntentAction Action, IntentTarget? Target, JsonObject Args);

/// <summary>
/// Block 6b as a planner (the redesign of 10 Dec 2026): the model gets
/// a dozen typed step tools instead of one function per grammar action, and breaks the whole
/// request into steps at once ("open notepad, write hello and save it" is open_app, type_text,
/// press_keys). The steps go into a queue (<see cref="SlmEscalation"/>) and run one at a time;
/// each is bound to a fresh screen just before it runs (<see cref="Bind"/>).
/// </summary>
public sealed class SlmPlanner(SlmConfig config, SlmPrompt prompt, IControlMatcher matcher, Thresholds thresholds,
    IReadOnlyDictionary<string, string> appAliases)
{
    public const string OpenApp = "open_app";
    public const string SwitchApp = "switch_app";
    public const string Window = "window";
    public const string Click = "click";
    public const string FocusField = "focus_field";
    public const string TypeText = "type_text";
    public const string PressKeys = "press_keys";

    /// <summary>
    /// 16 Dec 2026 (SLM test, scripts/test-slm.ps1): "open a new tab and open YouTube in it" had no step to go to a
    /// website, so the model typed the address with type_text (dropped: never said) or pressed it as keys. Run as
    /// Ctrl+L, the address typed, Enter (<see cref="AimAtApps"/>).
    /// </summary>
    public const string GoToWebsite = "go_to_website";

    /// <summary>
    /// 17 Dec 2026 (live run: "open YouTube and search for Virat Kohli" clicked "Search with your voice"): search the
    /// website in front with its own search box. No site is named anywhere: when its turn comes, the box is found
    /// on the page as it is then (<see cref="SearchBox"/>), and the step runs as focus, the words typed, Enter.
    /// </summary>
    public const string SearchPage = "search_page";
    public const string Scroll = "scroll";
    public const string SelectAll = "select_all";
    public const string Format = "format";
    public const string AskUser = "ask_user";
    // The native tools (Assistant.Act's capabilities).
    public const string SystemGet = "system_get";
    public const string SystemSet = "system_set";
    public const string Open = "open";

    /// <summary>system_get / system_set's property: the names of Assistant.Act's capability registry (WindowsCapabilities).</summary>
    public static readonly string[] SystemProperties = ["volume", "mute", "brightness", "dark_mode", "media"];

    /// <summary>The Settings pages open knows (data/settings-catalog.yaml); set by the pipeline.</summary>
    public SettingsCatalog Settings { get; set; } = SettingsCatalog.Empty;

    /// <summary>
    /// 21 Dec 2026: the endings a spoken web address may have ("in" in "amazon dot in"): formatting.yaml
    /// email.tlds. Empty: spoken addresses are left as words (<see cref="Text.SpokenAddress"/>).
    /// </summary>
    public IReadOnlySet<string> WebEndings { get; init; } = new HashSet<string>();

    private static readonly string[] NativeToolNames = [SystemGet, SystemSet, Open];

    // Pattern-typed control tools and ui_find.
    public const string UiInvoke = "ui_invoke";
    public const string UiToggle = "ui_toggle";
    public const string UiSetValue = "ui_set_value";
    public const string UiSelect = "ui_select";
    public const string UiExpand = "ui_expand";
    public const string UiScrollTo = "ui_scroll_to";
    public const string UiFind = "ui_find";

    public static readonly string[] ContextToolNames = [UiInvoke, UiToggle, UiSetValue, UiSelect, UiExpand, UiScrollTo, UiFind];

    /// <summary>Phase 3: CATALOG and EXAMPLES for the words heard; set by the pipeline.</summary>
    public Context.Retrieval Retrieval { get; set; } = Context.Retrieval.Empty;

    /// <summary>Phase 3: "volume 20%, not muted, brightness 100%" from the host (cached there), or null.</summary>
    public Func<string?>? SystemStatus { get; set; }

    /// <summary>The planner's system prompt: the step tools, the native tools, then the screen.</summary>
    public string System => NativeSystem(BaseSystem) + ContextSystem;

    /// <summary>The base prompt with the native tools described, and the volume example moved to system_set. The same on every request.</summary>
    private static string NativeSystem(string baseSystem) =>
        baseSystem.Replace("\"turn the volume up a lot\" -> press_keys(keys=\"volume_up\", times=10)",
            "\"turn the volume up a lot\" -> system_set(property=\"volume\", change=\"+30\")", StringComparison.Ordinal)
        + "\n" + """
        Native tools (use them instead of keys or clicking through Settings):
        - system_set sets volume or brightness (value "0" to "100", or change "+10", "-20", "up", "down"),
          mute ("on" mutes, "off" unmutes), dark_mode ("on" / "off"), media ("play_pause", "next", "previous").
          Use it rather than volume or brightness keys. system_get reads one when the person asks what it is.
        - open opens a Windows Settings page by its name ("bluetooth", "display", "sound", "wifi", "night light",
          "default apps", "windows update") or an app, as the person said it.
        - No tool switches Wi-Fi, Bluetooth, night light, focus, battery saver or the magnifier: open their Settings page.
        More examples:
        "volume twenty percent" -> system_set(property="volume", value="20")
        "make the screen a bit dimmer" -> system_set(property="brightness", change="-10")
        "switch to dark mode" -> system_set(property="dark_mode", value="on")
        "skip this song" -> system_set(property="media", value="next")
        "open bluetooth settings" -> open(target="bluetooth settings")
        "what's the volume at" -> system_get(property="volume")
        """;

    public static readonly string[] WindowActions = ["minimize", "maximize", "restore", "close"];
    public static readonly string[] Styles = ["bold", "italic", "underline", "heading_1", "heading_2", "heading_3", "normal"];

    private string BaseSystem => $"""
        You turn what a person said into steps on their Windows PC. They cannot use a mouse or keyboard.
        Call one function per step, in the order the steps happen, at most {config.MaxPlanSteps} steps.
        Call EVERY step of the request now, all in this one answer: you will not be asked again and see
        no results. Each step runs after the one before, on the window in front at that moment.
        - open_app starts an app, or brings it to the front if it is already open. Later steps act on that app:
          never stop after open_app, call the steps that follow in it too.
        - window minimizes, maximizes, restores or closes the app in front. Give "app" only for another app.
        - click presses a button, link, tab, folder or list item, by its name: from CONTROLS for this window,
          otherwise as the person said it. When a control in CONTROLS does what is asked ("send" and a Send
          button), click it rather than pressing keys. focus_field is only for a text box the person wants to type in.
        - type_text types into the field that has focus: only words the person asked to have typed, exactly.
        - press_keys presses keys together: "ctrl+s" saves, "ctrl+c" copies, "ctrl+v" pastes, "ctrl+z" undoes,
          "ctrl+a" selects all, "f5" refreshes, "ctrl+home" top, "ctrl+end" end, "alt+left" back, "enter", "escape".
          Browser tabs are not windows: "ctrl+t" new tab, "ctrl+w" closes the tab, "ctrl+tab" next tab, "ctrl+shift+tab" previous.
          System: "volume_up", "volume_down", "volume_mute", "brightness_up", "brightness_down", "caps_lock", "play_pause";
          "times" repeats a key: volume moves 2% a press, brightness 10%.
        - go_to_website opens a website in the browser in front, by its address ("youtube.com"). Never type an
          address with type_text. In a new tab: press_keys(keys="ctrl+t") first.
        - search_page searches the website in front with its own search box: never click a search button or
          type the words yourself. After go_to_website when the site is not open yet.
        - format styles what was just typed (scope "that") or turns a style on or off for what is typed next ("on" / "off").
        - Most things people say near the computer are not requests to it: talking to someone, agreeing,
          thanking, thinking aloud. Then call no function and answer: none
        - Also answer none when no tool can do it (shut down, restart, sleep): never a different step instead.
        - Only when the person clearly asks the computer to act but leaves out which app or what text
          ("open that", "type it in there"), call ask_user with one short question.
        Examples:
        "would you start notepad, put in shopping list and save" -> open_app(app="notepad"); type_text(text="shopping list"); press_keys(keys="ctrl+s")
        "launch excel and type budget" -> open_app(app="excel"); type_text(text="budget")
        "shrink teams down" -> window(action="minimize", app="teams")
        "jump to edge and reload it" -> open_app(app="edge"); press_keys(keys="f5")
        "in firefox give me a fresh tab" -> open_app(app="firefox"); press_keys(keys="ctrl+t")
        "go to excel and press the save button" -> open_app(app="excel"); click(name="Save")
        "over to outlook and reply to this" -> open_app(app="outlook"); click(name="Reply")
        "go back to spotify and pause it" -> open_app(app="spotify"); click(name="Pause")
        "hop over to word, write Dear Sam and make it bold" -> open_app(app="word"); type_text(text="Dear Sam"); format(style="bold", scope="that")
        "bold on and write chapter one" -> format(style="bold", scope="on"); type_text(text="chapter one")
        "grab all of it and copy" -> press_keys(keys="ctrl+a"); press_keys(keys="ctrl+c")
        "take that back" -> press_keys(keys="ctrl+z")
        "jump to the end of the page" -> press_keys(keys="ctrl+end")
        "open a new tab then close it" -> press_keys(keys="ctrl+t"); press_keys(keys="ctrl+w")
        "open a new tab and go to youtube" -> press_keys(keys="ctrl+t"); go_to_website(address="youtube.com")
        "open gmail in chrome" -> open_app(app="chrome"); go_to_website(address="gmail.com")
        "go to wikipedia and look up black holes" -> go_to_website(address="wikipedia.org"); search_page(query="black holes")
        "turn the volume up a lot" -> press_keys(keys="volume_up", times=10)
        "open my inbox folder" -> click(name="Inbox")
        "scroll down a bunch" -> scroll(direction="down", amount=5)
        "I think we should leave at six" -> none
        "okay sounds great thanks" -> none
        "no I told him about it yesterday" -> none
        "shut down the computer" -> none
        "open that one" -> ask_user(question="Which app should I open?")
        """;

    /// <summary>The step tools: the same on every screen (names, not ids), so the server reads them once.</summary>
    private JsonArray BaseTools() =>
    [
        Function(OpenApp, "Start an app, or bring it to the front if it is already open.", ("app", Str("the app's name as the person said it"), true)),
        Function(Window, "Minimize, maximize, restore or close a window.",
            ("action", Enum(WindowActions), true), ("app", Str("only for another app than the one in front"), false)),
        Function(Click, "Click a button, link, tab, menu item or checkbox.", ("name", Str("the control's name"), true)),
        Function(FocusField, "Put the cursor in a text box or other control.", ("name", Str("the control's name"), true)),
        Function(TypeText, "Type text where the cursor is.", ("text", Str("exactly the words to type"), true)),
        Function(PressKeys, "Press keys together.", ("keys", Str("joined with +, e.g. ctrl+s, alt+f4, enter, page_down"), true),
            ("times", new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50, ["description"] = "how many times, default 1" }, false)),
        Function(GoToWebsite, "Go to a website in the browser in front (its address bar, then Enter).",
            ("address", Str("the site's address, e.g. youtube.com"), true)),
        Function(SearchPage, "Search the website in front with its own search box (the words typed there, then Enter).",
            ("query", Str("the words to search for, exactly as the person said them"), true)),
        Function(Scroll, "Scroll the window in front.",
            ("direction", Enum(["up", "down"]), true), ("amount", new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 20 }, false)),
        Function(SelectAll, "Select all the text in the field that has focus."),
        Function(Format, "Bold, italic, underline, heading or normal text.",
            ("style", Enum(Styles), true), ("scope", Enum(["that", "on", "off"]), false)),
        Function(AskUser, "Ask the person one short question when the request is missing something.", ("question", Str("the question"), true)),
    ];

    /// <summary>The step tools, then system_get, system_set and open, then the ui_* tools. The same on every request, so the server can cache them.</summary>
    public JsonArray Tools()
    {
        var tools = BaseTools();
        Append(tools, NativeToolList());
        Append(tools, ContextToolList());
        return tools;
    }

    /// <summary>17 Dec 2026: the tools without <paramref name="name"/> (a repair that must plan, not ask).</summary>
    public JsonArray ToolsWithout(string name)
    {
        var tools = Tools();
        foreach (var tool in tools.ToList())
            if (tool?["function"]?["name"]?.GetValue<string>() == name) tools.Remove(tool);
        return tools;
    }

    private static void Append(JsonArray tools, JsonArray more)
    {
        foreach (var tool in more.ToList())
        {
            more.Remove(tool);
            tools.Add(tool);
        }
    }

    private static JsonArray NativeToolList() =>
    [
        Function(SystemGet, "Read a system setting: volume, mute, brightness, dark_mode.", ("property", Enum(SystemProperties), true)),
        Function(SystemSet, "Set a system setting to a value, or change it by an amount.",
            ("property", Enum(SystemProperties), true),
            ("value", Str("absolute: 0 to 100 for volume and brightness; on or off for mute and dark_mode; play_pause, next or previous for media"), false),
            ("change", Str("relative: +10, -20, up, down, or toggle"), false)),
        Function(Open, "Open a Windows Settings page by name, or an app.", ("target", Str("the page or app as the person said it, e.g. bluetooth settings"), true)),
    ];

    public const int MaxNameChars = 80;
    public const int MaxControlChars = 40;

    public static string Clip(string text, int max)
    {
        var t = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>The live part of a prewarm, sent when a screen arrives: the app in front, its field and its controls' names.</summary>
    public string ScreenPart(ScreenSnapshot screen)
    {
        var sb = new StringBuilder();
        sb.Append($"APP IN FRONT: {screen.FocusedApp.Name}, window \"{Clip(screen.FocusedApp.WindowTitle, MaxNameChars)}\"\n");
        if (screen.OpenApps is { Count: > 0 } open)
            sb.Append($"OPEN APPS: {string.Join(", ", open.Take(12).Select(a => Clip(a, MaxControlChars)))}\n");
        sb.Append($"FOCUSED FIELD: {(screen.FocusedField is { } f ? $"\"{Clip(f.Name, MaxNameChars)}\" ({ContractEnum.ToWire(f.Kind)})" : "none")}\n");
        sb.Append("CONTROLS: ");
        var names = prompt.Controls(screen)
            .Where(c => c.Name.Trim().Length > 0 && !c.Patterns.Contains(ControlPattern.Window))
            .Select(c => $"{Clip(c.Name, MaxControlChars)} ({c.ControlType.ToLowerInvariant()})")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var kept = new List<string>();
        var length = 0;
        foreach (var name in names)
        {
            if (length + name.Length + 2 > config.MaxControlListChars && kept.Count > 0) break;
            kept.Add(name);
            length += name.Length + 2;
        }
        sb.Append(kept.Count == 0 ? "none" : string.Join("; ", kept));
        sb.Append('\n');
        return sb.ToString();
    }

    // ---- Reading the answer --------------------------------------------------------------------

    /// <summary>
    /// The calls as steps, or the problem with them (an unknown tool, a missing or wrong argument,
    /// keys that are not keys, too many steps). A tool name the model shortened or wrote in
    /// another form ("Window", "press") is read as the one tool it names.
    /// </summary>
    public IReadOnlyList<PlannedStep>? Read(IReadOnlyList<SlmToolCall> calls, out string? problem)
    {
        problem = null;
        var steps = new List<PlannedStep>();
        var tools = Tools();
        foreach (var raw in calls)
        {
            // Phase 2: the native tools' own names are not read as the step tools they resemble ("open" is not open_app).
            var named = raw.Name.Trim().ToLowerInvariant();
            // Phase 3: EXAMPLES show "-> none" for words that are not a command; a none() call is that answer, not a broken plan.
            if (named is "none" or "no_action" or "nothing")
            {
                SlmRepairs.Hit("none() read as no plan");
                continue;
            }
            var call = NativeToolNames.Contains(named) || ContextToolNames.Contains(named)
                ? raw with { Name = named } : SlmTools.Resolve(Normalize(raw), tools);
            if (call.Name != raw.Name) SlmRepairs.Hit($"tool name {Shorten(raw.Name)} read as {call.Name}");
            else if (!JsonNode.DeepEquals(call.Arguments, raw.Arguments)) SlmRepairs.Hit($"{call.Name}: arguments renamed");
            var args = call.Arguments is null ? null : (JsonObject)call.Arguments.DeepClone();
            // Phase 3: system_set(property="mute", state="off"): the value under another name.
            if (call.Name == SystemSet && args is not null && args["value"] is null && args["change"] is null
                && (args["state"] ?? args["level"] ?? args["percent"]) is { } other)
            {
                args["value"] = other.DeepClone();
                SlmRepairs.Hit("system_set: state read as value");
            }
            if (args is null)
            {
                problem = $"{call.Name}: arguments are not a JSON object ({call.RawArguments})";
                return null;
            }
            var step = new PlannedStep(call.Name, args);
            problem = Check(step);
            if (problem is not null) return null;
            steps.Add(step);
        }
        if (steps.Count > config.MaxPlanSteps)
        {
            problem = $"{steps.Count} steps, more than slm.max_plan_steps {config.MaxPlanSteps}";
            return null;
        }
        return steps;
    }

    /// <summary>
    /// The grammar-style names a model falls back on (field runs, 10 Dec: close_app, maximize_window,
    /// invoke) as the step tool they mean, their verb moved into the arguments.
    /// </summary>
    public static SlmToolCall Normalize(SlmToolCall call)
    {
        var name = call.Name.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        var args = call.Arguments is null ? null : (JsonObject)call.Arguments.DeepClone();
        SlmToolCall As(string tool, params (string Key, string Value)[] extra)
        {
            var a = args ?? [];
            foreach (var (k, v) in extra)
            {
                if (!a.ContainsKey(k)) a[k] = v;
            }
            if (a["window"] is { } w && !a.ContainsKey("app") && tool is Window)
            {
                a.Remove("window");
                a["app"] = w.DeepClone();
            }
            if (a["control"] is { } c && !a.ContainsKey("name") && tool is Click or FocusField)
            {
                a.Remove("control");
                a["name"] = c.DeepClone();
            }
            if (tool is GoToWebsite && !a.ContainsKey("address") && AddressKey(a) is { } key)
            {
                var address = a[key]!.DeepClone();
                a.Remove(key);
                a["address"] = address;
            }
            if (tool is SearchPage && !a.ContainsKey("query") && new[] { "text", "term", "terms", "q", "keywords", "search" }.FirstOrDefault(a.ContainsKey) is { } words)
            {
                var query = a[words]!.DeepClone();
                a.Remove(words);
                a["query"] = query;
            }
            return call with { Name = tool, Arguments = a, RawArguments = a.ToJsonString() };
        }
        var verb = name.Split('_')[0];
        // window(action "focus", app "outlook") (live bench, 10 Dec): bringing an app up is open_app.
        if (name == Window && args?["action"] is JsonValue wa && wa.TryGetValue<string>(out var w) && !WindowActions.Contains(w.ToLowerInvariant())
            && args["app"] is not null) return As(OpenApp);
        return name switch
        {
            _ when WindowActions.Contains(verb) && name is not "close_tab" => As(Window, ("action", verb)),
            "minimise_window" or "minimise" => As(Window, ("action", "minimize")),
            "maximise_window" or "maximise" => As(Window, ("action", "maximize")),
            "invoke" or "press_button" or "click_control" or "click_button" or "tap" or "toggle" => As(Click),
            GoToWebsite or "navigate" or "navigate_to" or "open_url" or "open_website" or "open_site" or "visit" or "browse" or "go_to_url" => As(GoToWebsite),
            "go_to" when args is not null && (args.ContainsKey("address") || AddressKey(args) is not null) => As(GoToWebsite),
            SearchPage or "search" or "search_site" or "search_website" or "site_search" or "search_on_site" or "search_for" => As(SearchPage),
            "focus" or "go_to" or "focus_control" => As(FocusField),
            "type" or "write" or "type_text" or "dictate" or "enter_text" => As(TypeText),
            "press" or "hit" or "key" or "keys" or "press_key" or "hotkey" or "shortcut" => As(PressKeys),
            "scroll_up" => As(Scroll, ("direction", "up")),
            "scroll_down" => As(Scroll, ("direction", "down")),
            "open" or "launch" or "start" or "start_app" or "launch_app" => As(OpenApp),
            "switch" or "switch_to" or "switch_app" or "go_to_app" or "focus_app" or "bring_up" => As(OpenApp),
            "bold" or "italic" or "underline" => As(Format, ("style", name)),
            "select" => As(SelectAll),
            "ask" or "clarify" => As(AskUser),
            _ => call,
        };
    }

    /// <summary>The argument a model put a website under, other than "address": url, website, site, link.</summary>
    private static string? AddressKey(JsonObject args) => new[] { "url", "website", "site", "link" }.FirstOrDefault(args.ContainsKey);

    private static string? Check(PlannedStep step)
    {
        string? Need(string key) => step.Text(key) is null ? $"{step.Tool} without {key}" : null;
        return step.Tool switch
        {
            OpenApp or SwitchApp => Need("app"),
            Window => step.Text("action") is { } a && WindowActions.Contains(a.ToLowerInvariant()) ? null : $"window action \"{step.Text("action")}\"",
            Click or FocusField => Need("name"),
            TypeText => step.Args["text"] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? null : "type_text without text",
            PressKeys => Keys(step.Text("keys")) is null ? $"\"{step.Text("keys")}\" is not keys" : null,
            GoToWebsite => Need("address") ?? (step.Text("address")!.Trim().Length is 0 or > 200 ? $"go_to_website address \"{step.Text("address")}\"" : null),
            SearchPage => Need("query") ?? (step.Text("query")!.Trim().Length is 0 or > 200 ? $"search_page query \"{step.Text("query")}\"" : null),
            Scroll => step.Text("direction") is "up" or "down" ? null : $"scroll direction \"{step.Text("direction")}\"",
            SelectAll => null,
            Format => step.Text("style") is { } s && Styles.Contains(s) ? (step.Text("scope") is null or "that" or "on" or "off" ? null : $"format scope \"{step.Text("scope")}\"") : $"format style \"{step.Text("style")}\"",
            AskUser => Need("question"),
            SystemGet => step.Text("property") is { } gp && SystemProperties.Contains(gp.ToLowerInvariant()) ? null : $"system_get property \"{step.Text("property")}\"",
            SystemSet => step.Text("property") is not { } sp || !SystemProperties.Contains(sp.ToLowerInvariant()) ? $"system_set property \"{step.Text("property")}\""
                : step.Args["value"] is null && step.Args["change"] is null ? "system_set without value or change" : null,
            Open => Need("target"),
            UiInvoke or UiSelect or UiScrollTo => Need("target"),
            UiToggle => Need("target") ?? (step.Text("state") is null or "on" or "off" ? null : $"ui_toggle state \"{step.Text("state")}\""),
            UiSetValue => Need("target") ?? (step.Args["value"] is null ? "ui_set_value without value" : null),
            UiExpand => Need("target") ?? (step.Text("action") is null or "open" or "close" or "expand" or "collapse" ? null : $"ui_expand action \"{step.Text("action")}\""),
            UiFind => Need("query"),
            _ => $"\"{step.Tool}\" is not a step tool",
        };
    }

    /// <summary>
    /// type_text steps whose words were mostly not said are taken out (live bench, 10 Dec: "I want to
    /// attach a file to this" planned typing "Please find attached the file."). Text to type comes from
    /// the person, never from the model. Numbers pass ("six" may come back as 6). A web address, typed or
    /// gone to (go_to_website), is kept when its site's name was said ("YouTube": youtube.com, 16 Dec 2026).
    /// </summary>
    public static IReadOnlyList<PlannedStep> KeepSaid(IReadOnlyList<PlannedStep> steps, string heard, out List<string> dropped)
    {
        var heardWords = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var said = heardWords.ToHashSet(StringComparer.Ordinal);
        dropped = [];
        var kept = new List<PlannedStep>();
        var tabs = (said.Contains("tab") || said.Contains("tabs")) && !said.Contains("window");
        var windowStep = steps.Any(s => s.Tool == Window);
        // The keys the plan presses itself: a tab step it already has is not added again (16 Dec 2026: open_app(chrome)
        // then ctrl+t became two new tabs).
        var planKeys = steps.Where(s => s.Tool == PressKeys).Select(s => KeyText(s.Text("keys"))).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var original in steps)
        {
            var asKeys = tabs ? AsTabKeys(original, said, TextNorm.Simplify(heard), planKeys) : original;
            if (asKeys is null)
            {
                SlmRepairs.Hit("browser tab: window close dropped, the plan presses ctrl+w itself");
                continue;
            }
            var step = asKeys;
            if (!windowStep && AsWindowStep(step, said) is { } sized)
            {
                SlmRepairs.Hit($"keys nobody said became window {sized.Text("action")}");
                step = sized;
                windowStep = true;
            }
            if (!ReferenceEquals(step, original)) SlmRepairs.Hit($"browser tab: {original.Tool} became keys");
            if (step.Tool == GoToWebsite || (step.Tool == TypeText && IsWebAddress(step.Text("text"))))
            {
                var address = step.Tool == GoToWebsite ? step.Text("address")! : step.Text("text")!;
                // A search typed in the address bar ("weather in bangalore") is words, judged as typed text is.
                var sayable = address.Trim().Any(char.IsWhiteSpace)
                    ? WordsSaid(TextNorm.Simplify(address).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.All(char.IsDigit)).ToList(), said)
                    : SiteSaid(address, heardWords) && WordsSaid(QueryWords(address), said); // 17 Dec 2026: a search the model wrote into the address
                if (!sayable)
                {
                    SlmRepairs.Hit($"{step.Tool} dropped: the site was not said");
                    dropped.Add(Describe(step));
                    continue;
                }
                if (!address.Trim().Any(char.IsWhiteSpace) && AsSaid(address, heard) is { } own)
                {
                    SlmRepairs.Hit(IsWebAddress(own) ? $"{step.Tool}: the ending said, not the model's" : $"{step.Tool}: no ending said, the browser picks");
                    var args = (JsonObject)step.Args.DeepClone();
                    args[step.Tool == GoToWebsite ? "address" : "text"] = own;
                    if (step.Tool == TypeText) args[WebsiteArg] = true; // "amazon" no longer looks like an address
                    step = step with { Args = args };
                }
            }
            else if (step.Tool == SearchPage)
            {
                // 17 Dec 2026: the words searched for come from the person, as typed text does.
                var words = TextNorm.Simplify(step.Text("query") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.All(char.IsDigit)).ToList();
                if (words.Count == 0 || !WordsSaid(words, said))
                {
                    SlmRepairs.Hit("search_page dropped: words not said");
                    dropped.Add(Describe(step));
                    continue;
                }
            }
            else if (step.Tool is TypeText or UiSetValue) // Phase 3: ui_set_value's text comes from the person too
            {
                var words = TextNorm.Simplify(step.Tool == TypeText ? step.Args["text"]?.GetValue<string>() ?? "" : Plain(step.Args["value"])).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(w => !w.All(char.IsDigit)).ToList();
                // Words never said; or the whole utterance as the text ("send my love to everyone at
                // home" in command mode, live bench): said, but not asked to be typed.
                if (words.Count > 0 && (!WordsSaid(words, said) || words.Count >= 0.85 * said.Count))
                {
                    SlmRepairs.Hit("type_text dropped: words not said");
                    dropped.Add(Describe(step));
                    continue;
                }
            }
            else if (step.Tool is SystemGet or SystemSet && step.Text("property")?.ToLowerInvariant() is { } property
                && PropertyWords.TryGetValue(property, out var named) && !named.Any(c => Contains(said, c)))
            {
                SlmRepairs.Hit("system step dropped: property not said");
                dropped.Add(Describe(step));
                continue;
            }
            else if (step.Tool == Window && step.Text("action")?.ToLowerInvariant() is "minimize" && UiParts.Any(p => Contains(said, p)) && !said.Contains("window"))
            {
                // Phase 4 (desktop run, 10 Dec 22:09: "hide the status bar" minimised Notepad): "hide" names a part of the window.
                SlmRepairs.Hit("window step dropped: a part of the window was named");
                dropped.Add(Describe(step));
                continue;
            }
            else if (step.Tool == Window && step.Text("action")?.ToLowerInvariant() is { } action
                && WindowWords.TryGetValue(action, out var cues) && !cues.Any(c => Contains(said, c)))
            {
                // A window step nobody asked for (live bench: "show me my sent items" planned
                // maximize first; "go back to chrome" planned minimize first).
                SlmRepairs.Hit("window step dropped: not asked for");
                dropped.Add(Describe(step));
                continue;
            }
            kept.Add(step);
        }
        return kept;
    }

    /// <summary>
    /// 14 Dec 2026 live run: "open calculator and make it full screen" planned open_app, then
    /// press_keys Ctrl+Shift+Enter, which did nothing and was reported done (keys are not checked).
    /// A press_keys step none of whose keys were said, in a plan with no window step, when the words
    /// ask to maximise, minimise or restore (<see cref="StrictWindowWords"/>; never close), is that window
    /// step. Null: leave the step as it is.
    /// </summary>
    private static PlannedStep? AsWindowStep(PlannedStep step, HashSet<string> said)
    {
        if (step.Tool != PressKeys || step.Text("keys") is not { Length: > 0 } keys) return null;
        var parts = keys.ToLowerInvariant().Split(['+', ' ', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => said.Contains(p) || (p is "ctrl" && said.Contains("control")) || (p is "win" && said.Contains("windows")) || (p is "esc" && said.Contains("escape")))) return null;
        foreach (var (action, cues) in StrictWindowWords)
        {
            if (cues.Any(c => Contains(said, c))) return new(Window, new JsonObject { ["action"] = action });
        }
        return null;
    }

    /// <summary>Only words that mean nothing but the window's size: not "down" (scroll down) or "back" (go back).</summary>
    private static readonly (string Action, string[] Cues)[] StrictWindowWords =
    [
        ("maximize", ["maximize", "maximise", "maximized", "maximised", "full screen", "fullscreen", "whole screen", "entire screen"]),
        ("minimize", ["minimize", "minimise", "minimized", "minimised"]),
        ("restore", ["restore", "unmaximize", "unmaximise"]),
    ];

    /// <summary>
    /// "Tab" said and "window" not: a browser tab is not a window or an app (field run 10 Dec, 14:12:
    /// "close this tab" closed the window three times; "switch to a different tab" opened an app
    /// called New Tab). Closing the window in front becomes Ctrl+W; opening a "tab" app becomes
    /// Ctrl+T, or Ctrl+Tab when the person asked to switch.
    /// </summary>
    /// <remarks>
    /// 16 Dec 2026 (SLM test): when the plan presses the tab keys itself ("open a new tab and open YouTube in it" came
    /// back as open_app(chrome); press_keys(ctrl+t)), the open_app step is left for <see cref="AimAtApps"/> (skipped
    /// when the browser is in front already) and a window close is dropped, so no tab is opened or closed twice.
    /// Null: drop the step.
    /// </remarks>
    private static PlannedStep? AsTabKeys(PlannedStep step, HashSet<string> said, string heard, IReadOnlySet<string> planKeys)
    {
        static PlannedStep Keys(string keys) => new(PressKeys, new JsonObject { ["keys"] = keys });
        // The app the model named, if the person did not say it ("close this tab" came back as
        // window close on Outlook; "switch to a different tab" as switching to Outlook).
        var app = step.Text("app") is { } named ? TextNorm.Simplify(named).Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        var appSaid = app.Length > 0 && app.Any(w => w is not ("tab" or "tabs" or "new") && said.Contains(w));
        // Phase 4 (desktop run, 10 Dec 22:09): "shut this notepad tab" is a tab of Notepad, not the Notepad window.
        var tabOfApp = app.Any(w => w is not ("tab" or "tabs" or "new") && (" " + heard + " ").Contains($" {w} tab", StringComparison.Ordinal));
        if (step.Tool == Window && step.Text("action")?.ToLowerInvariant() == "close" && (!appSaid || tabOfApp))
            return planKeys.Contains("ctrl+w") ? null : Keys("ctrl+w");
        if (step.Tool == OpenApp && (app.Any(w => w is "tab" or "tabs") || !appSaid))
        {
            var keys = said.Overlaps(["switch", "next", "different", "other", "another"]) && !said.Contains("new") ? "ctrl+tab" : "ctrl+t";
            if (!planKeys.Contains(keys)) return Keys(keys);
            // An app called "New Tab" is never right; any other app (the browser) is.
            return app.Any(w => w is "tab" or "tabs") ? null : step;
        }
        return step;
    }

    /// <summary>"ctrl+t", "Ctrl + T": the keys as one comparable string, or null when they are not keys.</summary>
    private static string? KeyText(string? keys) => Keys(keys) is { } parsed ? string.Join("+", parsed) : null;

    /// <summary>Most of the words were said (numbers aside): text to type comes from the person.</summary>
    private static bool WordsSaid(IReadOnlyList<string> words, HashSet<string> said) =>
        words.Count == 0 || words.Count(said.Contains) >= Math.Ceiling(words.Count * 0.6);

    /// <summary>"https://www.youtube.com", "www.bbc.co.uk", "gmail.com/inbox": one word with a site's name and ending.</summary>
    /// <summary>
    /// 17 Dec 2026: the window's address bar, for a website's steps (Ctrl+L, the address, Enter): a text box outside the
    /// page (the toolbar, or no landmark) that holds a web address or is named for one ("Address and search bar").
    /// Null: no browser in front. No browser is named.
    /// </summary>
    public static ControlInfo? AddressBar(ScreenSnapshot screen) => screen.Controls.FirstOrDefault(c =>
        c.Enabled && c.ControlType is "Edit" or "ComboBox" && c.Patterns.Contains(ControlPattern.Value) && c.Landmark is null or "menu"
        && ((c.State is { } state && state.StartsWith("value=", StringComparison.Ordinal) && IsWebAddress(state["value=".Length..]))
            || TextNorm.Simplify(c.Name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("address")));

    /// <summary>17 Dec 2026: a whole region (a page, a pane) with nothing to press on it: not a click target.</summary>
    private static bool IsRegion(ControlInfo control) =>
        control.ControlType is "Document" or "Pane"
        && !control.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.SelectionItem or ControlPattern.ExpandCollapse);

    /// <summary>17 Dec 2026: the steps from <paramref name="index"/> go to a website: Ctrl+L, then a web address typed.</summary>
    public static bool GoesToWebsite(IReadOnlyList<PlannedStep> steps, int index) =>
        index >= 0 && index + 1 < steps.Count && steps[index].Tool == PressKeys && KeyText(steps[index].Text("keys")) == "ctrl+l"
        && IsWebsiteText(steps[index + 1]);

    public static bool IsWebAddress(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.Length == 0 || t.Any(char.IsWhiteSpace)) return false;
        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return true;
        var labels = t.Split('/', '?', '#')[0].Split('.');
        return labels.Length >= 2 && labels.All(l => l.Length > 0 && l.All(c => char.IsLetterOrDigit(c) || c == '-'))
            && labels[^1].Length >= 2 && labels[^1].All(char.IsLetter);
    }

    /// <summary>The names in a site's address, without the scheme, "www" and the endings: "mail.google.com" -> mail, google.</summary>
    public static IReadOnlyList<string> SiteNames(string address)
    {
        var t = address.Trim().ToLowerInvariant();
        foreach (var scheme in new[] { "https://", "http://" })
        {
            if (t.StartsWith(scheme, StringComparison.Ordinal)) t = t[scheme.Length..];
        }
        var labels = t.Split('/', '?', '#')[0].Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (labels.Count >= 2) labels.RemoveAt(labels.Count - 1);
        labels.RemoveAll(l => l is "www" or "m" or "co" or "com" or "org" or "net" or "gov" or "ac" or "edu");
        return [.. labels.Select(l => l.Replace("-", "", StringComparison.Ordinal)).Where(l => l.Length > 0)];
    }

    /// <summary>
    /// 21 Dec 2026: <paramref name="address"/> as the person said it, or null to keep it as the model wrote it.
    /// <list type="bullet">
    /// <item>They said the same site with an ending: that ending. "amazon.in" said, "amazon.com/s?k=shoes" written:
    /// "amazon.in/s?k=shoes".</item>
    /// <item>They said the site's name with no ending ("open amazon"): the name alone, "amazon", when the model wrote
    /// just that site ("amazon.com", "https://www.youtube.com/"). The ending was the model's guess; the browser picks
    /// the site (its history, else a search). The user chose this on 21 Dec 2026: "amazon" went to amazon.com for a
    /// person who uses amazon.in. An address with a page or a search in it, or with more than one name
    /// ("mail.google.com"), is kept.</item>
    /// </list>
    /// The words reach here with spoken addresses joined (<see cref="Text.SpokenAddress.Join"/>).
    /// </summary>
    public static string? AsSaid(string address, string heard)
    {
        var (prefix, host, after) = HostParts(address);
        var names = SiteNames(host);
        if (names.Count == 0) return null;
        foreach (var token in heard.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var said = token.Trim().TrimEnd('.', ',', '!', '?', ';', ':').TrimStart('"', '\'', '(');
            if (!IsWebAddress(said)) continue;
            var saidHost = HostParts(said).Host;
            if (!SiteNames(saidHost).SequenceEqual(names, StringComparer.Ordinal)) continue;
            if (Bare(saidHost) == Bare(host)) return null;
            return prefix + saidHost.ToLowerInvariant() + after;
        }
        if (names.Count != 1 || after.Trim('/').Length > 0 || !IsWebAddress(host)) return null;
        var labels = host.ToLowerInvariant().Split('.').SkipWhile(l => l is "www" or "m").ToList();
        return labels.Count >= 2 ? labels[0] : null;

        static string Bare(string h) => (h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h[4..] : h).ToLowerInvariant();
    }

    /// <summary>
    /// 21 Dec 2026: on the type_text step of a website's steps (<see cref="WebsiteSteps"/>): what is typed goes in the
    /// address bar, whether or not it looks like an address ("amazon"). Never sent: the intent takes only the text.
    /// </summary>
    public const string WebsiteArg = "website";

    private static bool IsWebsiteText(PlannedStep step) =>
        step.Tool == TypeText && (step.Args[WebsiteArg] is JsonValue v && v.TryGetValue<bool>(out var website) && website || IsWebAddress(step.Text("text")));

    /// <summary>"https://www.amazon.com/s?k=x" -> ("https://", "www.amazon.com", "/s?k=x").</summary>
    private static (string Prefix, string Host, string After) HostParts(string address)
    {
        var t = address.Trim();
        var start = 0;
        foreach (var scheme in new[] { "https://", "http://" })
        {
            if (t.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                start = scheme.Length;
                break;
            }
        }
        var end = t.IndexOfAny(['/', '?', '#'], start);
        if (end < 0) end = t.Length;
        return (t[..start], t[start..end], t[end..]);
    }

    /// <summary>One of the site's names was said, as one word or run together ("you tube": youtube).</summary>
    private static bool SiteSaid(string address, IReadOnlyList<string> heardWords)
    {
        var heard = new HashSet<string>(heardWords, StringComparer.Ordinal);
        for (var i = 0; i + 1 < heardWords.Count; i++)
        {
            heard.Add(heardWords[i] + heardWords[i + 1]);
            if (i + 2 < heardWords.Count) heard.Add(heardWords[i] + heardWords[i + 1] + heardWords[i + 2]);
        }
        return SiteNames(address).Any(heard.Contains);
    }

    /// <summary>
    /// go_to_website as the steps Block 10 runs: Ctrl+L (the address bar), the address typed, Enter. The address is
    /// typed as it is: a bare name ("amazon") too, and the browser finds it (its own history first, else a search),
    /// as a search ("weather in bangalore") is. 21 Dec 2026: a bare name used to get ".com", so "amazon" went to
    /// amazon.com for a person who uses amazon.in; no ending is added now.
    /// </summary>
    public static IReadOnlyList<PlannedStep> WebsiteSteps(PlannedStep step)
    {
        var address = step.Text("address")!.Trim();
        return
        [
            new(PressKeys, new JsonObject { ["keys"] = "ctrl+l" }),
            new(TypeText, new JsonObject { ["text"] = address, [WebsiteArg] = true }),
            new(PressKeys, new JsonObject { ["keys"] = "enter" }),
        ];
    }

    /// <summary>The words in a web address's query string ("results?search_query=virat+kohli": virat, kohli), numbers aside.</summary>
    public static List<string> QueryWords(string address)
    {
        var at = address.IndexOf('?');
        if (at < 0) return [];
        var values = address[(at + 1)..].Split('#')[0].Split('&').Select(p => p.Contains('=') ? p[(p.IndexOf('=') + 1)..] : p);
        var text = string.Join(' ', values.Select(v => Uri.UnescapeDataString(v.Replace('+', ' '))));
        return [.. TextNorm.Simplify(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.All(char.IsDigit))];
    }

    /// <summary>A FocusField step's control id on the screen it was made for (<see cref="SearchSteps"/>); never from the model.</summary>
    public const string ScreenControlArg = "screen_control_id";

    /// <summary>
    /// 17 Dec 2026: the search box of the website in front, for any site: a box that takes text (an edit, or a combo
    /// box) whose name says search, in the page rather than a toolbar (the browser's own address bar is in one), and
    /// not holding a web address (an address bar does). The widest one when there are several. Null: none on screen.
    /// </summary>
    public static ControlInfo? SearchBox(ScreenSnapshot screen) => screen.Controls
        .Where(c => c.Enabled && (c.ControlType == "Edit" || c.ControlType == "ComboBox")
            && TextNorm.Simplify(c.Name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("search")
            && c.Landmark is null or "content" or "dialog"
            && !(c.State is { } state && state.StartsWith("value=", StringComparison.Ordinal) && IsWebAddress(state["value=".Length..])))
        .OrderBy(c => c.Landmark == "content" ? 0 : 1)
        .ThenBy(c => c.Patterns.Contains(ControlPattern.Value) ? 0 : 1)
        .ThenByDescending(c => c.Rect.Count == 4 ? c.Rect[2] : 0)
        .FirstOrDefault();

    /// <summary>
    /// search_page as the steps Block 10 runs on <paramref name="screen"/>: the page's search box focused, the words
    /// typed, Enter. Null when the page shows no search box (<see cref="SearchBox"/>).
    /// </summary>
    /// <summary>
    /// 17 Dec 2026 (live run 15:04 and 15:50: "search for ..." on a new tab, rejected: no search box): with no website
    /// loaded (an address bar with no address in it) and no search box on the page, the browser's address bar is the
    /// search box: Ctrl+L, the words, Enter. A website loaded without a search box gets null (it was not searched).
    /// </summary>
    public static IReadOnlyList<PlannedStep>? SearchOrWebSearchSteps(PlannedStep step, ScreenSnapshot screen) =>
        SearchSteps(step, screen)
        ?? (AddressBar(screen) is { } bar && !(bar.State is { } state && state.StartsWith("value=", StringComparison.Ordinal) && state.Length > "value=".Length)
            ? [
                new(PressKeys, new JsonObject { ["keys"] = "ctrl+l" }),
                new(TypeText, new JsonObject { ["text"] = step.Text("query")!.Trim() }),
                new(PressKeys, new JsonObject { ["keys"] = "enter" }),
            ]
            : null);

    public static IReadOnlyList<PlannedStep>? SearchSteps(PlannedStep step, ScreenSnapshot screen) => SearchBox(screen) is not { } box ? null :
    [
        new(FocusField, new JsonObject { ["name"] = box.Name, [ScreenControlArg] = box.Id }),
        new(TypeText, new JsonObject { ["text"] = step.Text("query")!.Trim() }),
        new(PressKeys, new JsonObject { ["keys"] = "enter" }),
    ];

    /// <summary>
    /// Phase 2: words that name each system property; a system_get / system_set step needs one of them
    /// in what was said (planner bench, 10 Dec: "turn on night light" came back as dark_mode on,
    /// "switch bluetooth off" as mute off, "turn on the magnifier" as dark_mode on).
    /// </summary>
    private static readonly Dictionary<string, string[]> PropertyWords = new()
    {
        ["volume"] = ["volume", "sound", "loud", "louder", "quiet", "quieter", "softer", "audio", "speaker", "speakers"],
        ["mute"] = ["mute", "unmute", "muted", "unmuted", "silence", "sound", "volume", "audio"],
        ["brightness"] = ["brightness", "bright", "brighter", "dim", "dimmer", "screen", "display"],
        ["dark_mode"] = ["dark", "light mode", "light theme", "theme"],
        ["media"] = ["music", "song", "songs", "track", "tune", "play", "pause", "resume", "next", "previous", "skip", "playing", "playback", "media", "video", "podcast"],
    };

    /// <summary>Phase 4: parts of a window; "hide the status bar" hides one, not the window (multi-word ones as one string).</summary>
    public static readonly string[] UiParts = ["status bar", "toolbar", "tool bar", "menu", "menu bar", "ribbon", "sidebar", "side bar", "panel", "pane", "title bar", "address bar", "bookmarks bar", "navigation pane", "ruler"];

    /// <summary>Words that ask for each window action; a window step needs one of them in what was said.</summary>
    private static readonly Dictionary<string, string[]> WindowWords = new()
    {
        ["minimize"] = ["minimize", "minimise", "minimized", "minimised", "shrink", "hide", "out of", "away", "down", "tuck", "collapse"],
        ["maximize"] = ["maximize", "maximise", "maximized", "maximised", "full screen", "fullscreen", "whole screen", "entire screen", "bigger", "big", "enlarge", "expand", "large"],
        ["restore"] = ["restore", "normal", "unmaximize", "un maximize", "smaller", "back", "regular", "original"],
        ["close"] = ["close", "quit", "exit", "shut", "kill", "rid", "done with", "end"],
    };

    private static bool Contains(HashSet<string> said, string cue) =>
        cue.Contains(' ') ? cue.Split(' ').All(said.Contains) : said.Contains(cue);

    /// <summary>press_keys' "times", 1 to 50, or null.</summary>
    public static int? Times(PlannedStep step) => step.Number("times") is int n and > 0 ? Math.Min(n, 50) : null;

    /// <summary>"ctrl+s", "Ctrl + Shift + T", "page_down" to wire key names; null if any part is not a key.</summary>
    public static IReadOnlyList<string>? Keys(string? keys)
    {
        if (keys is null) return null;
        var words = keys.ToLowerInvariant().Replace('+', ' ').Replace('_', ' ').Replace('-', ' ').Replace(',', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? null : KeyNames.Parse(words);
    }

    /// <summary>
    /// Window steps on another app get a switch_app first, and the app is taken off ("maximize
    /// chrome" with Claude in front). A window step after a minimise names the minimised app, not
    /// whatever came up instead (field run 10 Dec). Done once, on the screen the plan was made on.
    /// </summary>
    public IReadOnlyList<PlannedStep> AimAtApps(IReadOnlyList<PlannedStep> steps, ScreenSnapshot screen) => AimAtApps(steps, screen, out _);

    /// <param name="fromFirst">
    /// How many of the steps returned stand for steps[0]: 0 when it was left out (its app in front already, its
    /// field focused), 2 for a switch_app added before it. An early-started step 1 uses it (17 Dec 2026).
    /// </param>
    public IReadOnlyList<PlannedStep> AimAtApps(IReadOnlyList<PlannedStep> steps, ScreenSnapshot screen, out int fromFirst)
    {
        var result = new List<PlannedStep>();
        string? inFront = screen.FocusedApp.Name;
        string? minimized = null;
        var moved = false;
        fromFirst = 0;
        var website = false;
        for (var index = 0; index < steps.Count; index++)
        {
            if (index == 1) fromFirst = result.Count;
            var step = steps[index];
            // 17 Dec 2026 (live run): go_to_website presses Enter itself; the model's own Enter after it went to the page.
            if (website && step.Tool == PressKeys && KeyText(step.Text("keys")) == "enter" && Times(step) is null or 1)
            {
                SlmRepairs.Hit("enter after go_to_website dropped: it presses Enter itself");
                website = false;
                continue;
            }
            website = false;
            var args = (JsonObject)step.Args.DeepClone();
            // focus_field on the field that already has focus, before any window change (live bench): a no-op step.
            if (step.Tool == FocusField && !moved && steps.Count > 1 && screen.FocusedField is { } focused
                && TextNorm.Simplify(ControlName(step.Text("name")!)) is var said && said.Length > 0 && TextNorm.Simplify(focused.Name).StartsWith(said, StringComparison.Ordinal))
            {
                SlmRepairs.Hit("focus_field skipped: already focused");
                continue;
            }
            if (step.Tool is Window or OpenApp or SwitchApp or Open) moved = true;
            if (step.Tool == Window)
            {
                var named = step.Text("app");
                args.Remove("app");
                if (named is null && inFront is null && minimized is not null) named = minimized;
                if (named is not null && !(inFront is not null && IsApp(named, inFront, screen)))
                {
                    SlmRepairs.Hit("switch_app added before a window step");
                    result.Add(new PlannedStep(SwitchApp, new JsonObject { ["app"] = named }));
                    inFront = named;
                }
                var action = step.Text("action")!.ToLowerInvariant();
                if (action == "minimize") minimized = inFront;
                if (action is "minimize" or "close") inFront = null;
            }
            else if (step.Tool is OpenApp or SwitchApp)
            {
                // "show me my sent items" -> open_app(outlook); click: Outlook is in front already, and
                // the step only adds a question. Kept when it is the whole plan.
                if (steps.Count > 1 && inFront is not null && IsApp(step.Text("app")!, inFront, screen))
                {
                    SlmRepairs.Hit("open_app skipped: already in front");
                    continue;
                }
                inFront = step.Text("app");
            }
            else if (step.Tool == GoToWebsite)
            {
                result.AddRange(WebsiteSteps(step));
                website = true;
                continue;
            }
            else if (step.Tool == SearchPage && result.Count > 0 && result[^1].Tool == PressKeys && KeyText(result[^1].Text("keys")) is "ctrl+t" or "ctrl+n")
            {
                // 17 Dec 2026 (SLM test): "open a new tab and search for weather in Bangalore" came back as ctrl+t; search_page.
                // A new tab has no website to search: the browser's address bar searches the web (no ".com" added).
                SlmRepairs.Hit("search_page on a new tab: searched from the address bar");
                result.AddRange(
                [
                    new(PressKeys, new JsonObject { ["keys"] = "ctrl+l" }),
                    new(TypeText, new JsonObject { ["text"] = step.Text("query")!.Trim() }),
                    new(PressKeys, new JsonObject { ["keys"] = "enter" }),
                ]);
                continue;
            }
            result.Add(step with { Args = args });
        }
        if (steps.Count == 1) fromFirst = result.Count;
        return result;
    }

    private bool IsApp(string said, string app, ScreenSnapshot screen)
    {
        static bool Same(string a, string b) =>
            a.Length > 0 && b.Length > 0 && (a == b || a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal));
        var s = TextNorm.Simplify(said);
        if (appAliases.TryGetValue(s, out var aliased)) s = TextNorm.Simplify(aliased);
        return Same(s, TextNorm.Simplify(app))
            || (app == screen.FocusedApp.Name && Same(s, TextNorm.Simplify(screen.FocusedApp.Process)));
    }

    // ---- Binding a step to the screen it runs on ---------------------------------------------

    /// <summary>
    /// The step as Block 10 runs it on <paramref name="screen"/> (captured just before), or the
    /// problem: no control with that name in the window now in front.
    /// </summary>
    public BoundStep? Bind(PlannedStep step, ScreenSnapshot screen, out string? problem)
    {
        problem = null;
        switch (step.Tool)
        {
            case OpenApp or SwitchApp:
            {
                var app = step.Text("app")!;
                if (appAliases.TryGetValue(TextNorm.Simplify(app), out var aliased)) app = aliased;
                return new(step.Tool == OpenApp ? IntentAction.OpenApp : IntentAction.SwitchApp, null, new JsonObject { ["app"] = app });
            }
            case Window:
            {
                var action = step.Text("action")!.ToLowerInvariant() switch
                {
                    "minimize" => IntentAction.MinimizeWindow,
                    "maximize" => IntentAction.MaximizeWindow,
                    "restore" => IntentAction.RestoreWindow,
                    _ => IntentAction.CloseWindow,
                };
                return new(action, Targets.FocusedWindow(screen), []);
            }
            case FocusField when step.Text(ScreenControlArg) is { } id && screen.Controls.FirstOrDefault(c => c.Id == id && c.Name == step.Text("name")) is { } exact:
                // 17 Dec 2026: the search box found on this screen (SearchSteps), not another control of the same name.
                return new(IntentAction.Focus, Targets.Of(exact, screen), new JsonObject { ["control_query"] = exact.Name, ["match_score"] = 1.0 });
            case SearchPage:
                problem = "search_page runs as the steps SearchSteps makes of it";
                return null;
            case Click or FocusField:
            {
                var name = ControlName(step.Text("name")!);
                // 17 Dec 2026 (live run 14:53): click("amazon") was matched to the web page itself (a Document named
                // "Amazon.com. Spend less. ..."), and clicking it clicks the middle of the page. A region is focused,
                // never clicked.
                var controls = screen.Controls.Where(c => !c.Patterns.Contains(ControlPattern.Window) && (step.Tool == FocusField || !IsRegion(c))).ToList();
                var ranked = matcher.Rank(name, controls);
                if ((ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, thresholds.ControlAccept)) && Bare(name) is { } bare)
                    ranked = matcher.Rank(bare, controls); // "the send button" -> "send"
                if (ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, thresholds.ControlAccept))
                {
                    problem = $"no control called \"{name}\" in {screen.FocusedApp.Name}"
                        + (ranked.Count > 0 ? $" (nearest: \"{ranked[0].Control.Name}\", {ranked[0].Score:0.00})" : "");
                    return null;
                }
                var control = ranked[0].Control;
                var action = step.Tool == FocusField ? IntentAction.Focus
                    : control.Patterns.Contains(ControlPattern.Toggle) ? IntentAction.Toggle // "click Bold" flips it
                    : IntentAction.Invoke;
                return new(action, Targets.Of(control, screen), new JsonObject { ["control_query"] = name, ["match_score"] = Score.Round(ranked[0].Score) });
            }
            case TypeText:
            {
                var text = step.Args["text"]!.GetValue<string>();
                return new(IntentAction.TypeText, Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen),
                    new JsonObject { ["text"] = text, ["verbatim"] = text });
            }
            case PressKeys:
                return new(IntentAction.PressKeys, Targets.FocusedWindow(screen),
                    Times(step) is int times and > 1
                        ? new JsonObject { ["keys"] = new JsonArray([.. Keys(step.Text("keys"))!.Select(k => (JsonNode?)k)]), ["times"] = times }
                        : new JsonObject { ["keys"] = new JsonArray([.. Keys(step.Text("keys"))!.Select(k => (JsonNode?)k)]) });
            case Scroll:
            {
                var args = new JsonObject { ["direction"] = step.Text("direction") };
                if (step.Number("amount") is int n and > 0) args["amount"] = Math.Min(n, 20);
                return new(IntentAction.Scroll, Targets.FocusedWindow(screen), args);
            }
            case SelectAll:
                return new(IntentAction.Select, Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen), new JsonObject { ["scope"] = "all" });
            case Format:
                return new(IntentAction.Format, Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen),
                    new JsonObject { ["style"] = step.Text("style"), ["scope"] = step.Text("scope") ?? "that" });
            case SystemGet or SystemSet:
            {
                var args = new JsonObject { ["property"] = step.Text("property")!.ToLowerInvariant() };
                if (step.Tool == SystemSet && step.Args["value"] is { } value) args["value"] = value.DeepClone();
                if (step.Tool == SystemSet && step.Args["change"] is { } change) args["change"] = change.DeepClone();
                return new(step.Tool == SystemGet ? IntentAction.SystemGet : IntentAction.SystemSet, null, args);
            }
            case Open:
            {
                // A Settings page from data/settings-catalog.yaml; anything else is an app (open_app).
                var target = step.Text("target")!;
                var page = Settings.Find(target) ?? (TextNorm.Simplify(target).Split(' ').Contains("settings") ? Settings.Find("settings") : null);
                if (page is not null) return new(IntentAction.Open, null, new JsonObject { ["uri"] = page.Uri, ["name"] = page.Name, ["target"] = target });
                var app = appAliases.TryGetValue(TextNorm.Simplify(target), out var aliased) ? aliased : target;
                return new(IntentAction.OpenApp, null, new JsonObject { ["app"] = app });
            }
            case UiInvoke or UiToggle or UiSetValue or UiSelect or UiExpand or UiScrollTo:
                return BindControl(step, screen, out problem);
            default:
                problem = $"{step.Tool} is not a step that runs";
                return null;
        }
    }


    // ---- The screen in the prompt, and the ui_* tools ------------------------------------------

    /// <summary>The pattern-typed control tools and ui_find. click and focus_field stay as the fallback.</summary>
    private static JsonArray ContextToolList() =>
    [
        Function(UiInvoke, "Press a button, link or menu item on screen.", ("target", Str("the control's name from CONTROLS"), true)),
        Function(UiToggle, "Turn a checkbox or switch on or off.", ("target", Str("the control's name from CONTROLS"), true), ("state", Enum(["on", "off"]), false)),
        Function(UiSetValue, "Set a text box, number box or slider to a value.", ("target", Str("the control's name from CONTROLS"), true), ("value", Str("the text or number"), true)),
        Function(UiSelect, "Select a tab, list item, tree item or radio button.", ("target", Str("the control's name from CONTROLS"), true)),
        Function(UiExpand, "Open or close a drop-down, menu or tree node.", ("target", Str("the control's name from CONTROLS"), true), ("action", Enum(["open", "close"]), false)),
        Function(UiScrollTo, "Scroll a control into view.", ("target", Str("the control's name"), true)),
        Function(UiFind, "Look for a control that is not in CONTROLS (off screen, in another part of the window); the rest is planned again with what it finds.",
            ("query", Str("words for the control"), true)),
    ];

    /// <summary>The prompt's context v2 part: the same on every request.</summary>
    private const string ContextSystem = """

        Screen (context v2): STATE says the app in front, its window, the focused field and the volume and
        brightness; WINDOWS lists the open apps, front first. CONTROLS lists the window's controls by part of
        the window, as: role "name" state. CATALOG and EXAMPLES, when present, are things and solved requests
        that may fit; use them only if they do.
        For a control on screen use the tool that fits its role, with its name from CONTROLS:
        ui_toggle for a checkbox or switch (state "on" or "off"), ui_set_value for a text box, number box or
        slider, ui_select for a tab, list item or radio button, ui_expand for a drop-down or tree node,
        ui_invoke for a button or link. If the control is not listed, call ui_find(query) as the last step:
        the rest is planned again with what it finds.
        A setting that no system_set property covers (night light, Bluetooth, Wi-Fi) is its page, then the page's
        control by its likely name; the control is found on the page once it is open:
        "turn on night light" -> open(target="night light"); ui_toggle(target="Night light", state="on")
        "set the brightness slider to 60" in Settings -> ui_set_value(target="Brightness", value="60")
        "set the font size to 14" -> ui_set_value(target="Font size", value="14")
        """;

    /// <summary>The live part: state, windows, the ranked controls, catalog and examples, recent commands, the words.</summary>
    public string User(string heard, ScreenSnapshot screen, PipelineState state)
    {
        var sb = new StringBuilder();
        var field = screen.FocusedField is { } f ? $"\"{Clip(f.Name, MaxNameChars)}\" ({ContractEnum.ToWire(f.Kind)})" : "none";
        var status = SystemStatus?.Invoke();
        sb.Append($"STATE: app {screen.FocusedApp.Name}, window \"{Clip(screen.FocusedApp.WindowTitle, MaxNameChars)}\", focused field {field}"
            + (status is { Length: > 0 } ? $", {status}" : "") + "\n");
        if (screen.OpenApps is { Count: > 0 } open)
        {
            var minimized = (screen.MinimizedApps ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            sb.Append($"WINDOWS: {string.Join(", ", open.Take(12).Select(a => Clip(a, MaxControlChars) + (minimized.Contains(a) ? " (minimised)" : "")))}\n");
        }
        sb.Append(Context.ScreenTree.Render(screen, heard));
        sb.Append(Retrieval.Part(heard));
        sb.Append($"RECENT COMMANDS: {(state.RecentCommands.Count == 0 ? "none" : string.Join("; ", state.RecentCommands.Select(c => Clip(c, MaxNameChars))))}\n");
        sb.Append($"HEARD: \"{heard}\"\n");
        return sb.ToString();
    }

    /// <summary>The pattern a ui_* tool needs, to prefer controls that have it.</summary>
    private static ControlPattern? PatternFor(string tool) => tool switch
    {
        UiToggle => ControlPattern.Toggle,
        UiSetValue => null, // Value or RangeValue
        UiSelect => ControlPattern.SelectionItem,
        UiExpand => ControlPattern.ExpandCollapse,
        UiInvoke => ControlPattern.Invoke,
        _ => null,
    };

    /// <summary>A ui_* step bound by name to the screen now, controls with the tool's pattern first.</summary>
    private BoundStep? BindControl(PlannedStep step, ScreenSnapshot screen, out string? problem)
    {
        problem = null;
        var name = ControlName(step.Text("target")!);
        var all = screen.Controls.Where(c => !c.Patterns.Contains(ControlPattern.Window) && c.Name.Trim().Length > 0).ToList();
        var pattern = PatternFor(step.Tool);
        var fitting = step.Tool == UiSetValue
            ? all.Where(c => c.Patterns.Contains(ControlPattern.Value) || c.Patterns.Contains(ControlPattern.RangeValue)).ToList()
            : pattern is { } p ? all.Where(c => c.Patterns.Contains(p)).ToList() : all;
        (ControlInfo Control, double Score)? best = null;
        foreach (var pool in new[] { fitting, all })
        {
            var ranked = matcher.Rank(name, pool.Where(c => c.Patterns.Count > 0).ToList());
            if ((ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, thresholds.ControlAccept)) && Bare(name) is { } bare)
                ranked = matcher.Rank(bare, pool.Where(c => c.Patterns.Count > 0).ToList());
            if (ranked.Count > 0 && Score.AtLeast(ranked[0].Score, thresholds.ControlAccept))
            {
                best = (ranked[0].Control, ranked[0].Score);
                break;
            }
        }
        if (best is not { } chosen)
        {
            problem = $"no control called \"{name}\" in {screen.FocusedApp.Name}";
            return null;
        }
        var control = chosen.Control;
        var args = new JsonObject { ["control_query"] = name, ["match_score"] = Score.Round(chosen.Score) };
        IntentAction action;
        switch (step.Tool)
        {
            case UiToggle:
                action = IntentAction.Toggle;
                if (step.Text("state") is { } s) args["state"] = s;
                break;
            case UiSetValue:
                action = IntentAction.SetValue;
                args["value"] = Plain(step.Args["value"]);
                break;
            case UiExpand:
                action = step.Text("action") is "close" or "collapse" ? IntentAction.Collapse : IntentAction.Expand;
                break;
            case UiScrollTo:
                action = IntentAction.ScrollTo;
                break;
            default: // ui_invoke, ui_select: invoke presses, selects a selection item, flips a toggle
                action = control.Patterns.Contains(ControlPattern.Toggle) && step.Tool == UiInvoke ? IntentAction.Toggle : IntentAction.Invoke;
                break;
        }
        return new(action, Targets.Of(control, screen), args);
    }
    /// <summary>"Message body (document)" -> "Message body": the model copies the type CONTROLS shows after a name.</summary>
    public static string ControlName(string name)
    {
        var cut = name.LastIndexOf(" (", StringComparison.Ordinal);
        return cut > 0 && name.EndsWith(')') ? name[..cut].Trim() : name.Trim();
    }

    private static readonly HashSet<string> RoleWords = ["button", "link", "icon", "field", "box", "checkbox", "menu", "option", "item", "control"];

    /// <summary>The name without "the" before it and a role word after it ("the send button" -> "send"), or null if nothing came off.</summary>
    private static string? Bare(string name)
    {
        var words = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var before = words.Count;
        if (words.Count > 1 && words[0].Equals("the", StringComparison.OrdinalIgnoreCase)) words.RemoveAt(0);
        if (words.Count > 1 && RoleWords.Contains(words[^1].ToLowerInvariant())) words.RemoveAt(words.Count - 1);
        return words.Count < before ? string.Join(' ', words) : null;
    }

    // ---- Reading a plan back -----------------------------------------------------------------

    /// <summary>"Open notepad, type “hello”, then press Ctrl+S": the one question for the whole plan.</summary>
    public static string ReadBack(IReadOnlyList<PlannedStep> steps)
    {
        var parts = steps.Select(Describe).ToList();
        var text = parts.Count switch
        {
            0 => "",
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + ", then " + parts[^1],
        };
        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }

    public static string Describe(PlannedStep step) => step.Tool switch
    {
        OpenApp => $"open {step.Text("app")}",
        SwitchApp => $"switch to {step.Text("app")}",
        Window => $"{step.Text("action")?.ToLowerInvariant()} the window" + (step.Text("app") is { } app ? $" of {app}" : ""),
        Click => $"click {step.Text("name")}",
        FocusField => $"go to {step.Text("name")}",
        TypeText => $"type “{Shorten(step.Args["text"]?.GetValue<string>() ?? "")}”",
        GoToWebsite => $"go to {step.Text("address")}",
        SearchPage => $"search for “{Shorten(step.Text("query") ?? "")}”",
        PressKeys => $"press {KeyWireNames.Display(Keys(step.Text("keys")) ?? [])}" + (Times(step) is int t and > 1 ? $" {t} times" : ""),
        Scroll => $"scroll {step.Text("direction")}" + (step.Number("amount") is int n ? $" {n}" : ""),
        SelectAll => "select all",
        Format => step.Text("scope") is "on" or "off" ? $"{Style(step.Text("style"))} {step.Text("scope")}" : $"make it {Style(step.Text("style"))}",
        AskUser => $"ask “{step.Text("question")}”",
        SystemGet => $"read the {Spoken(step.Text("property"))}",
        SystemSet => step.Args["value"] is { } v ? $"set the {Spoken(step.Text("property"))} to {Plain(v)}" : $"change the {Spoken(step.Text("property"))} by {Plain(step.Args["change"])}",
        Open => $"open {step.Text("target")}",
        UiInvoke or UiSelect => $"click {step.Text("target")}",
        UiToggle => $"turn {step.Text("target")} {step.Text("state") ?? "over"}",
        UiSetValue => $"set {step.Text("target")} to {Plain(step.Args["value"])}",
        UiExpand => $"{(step.Text("action") is "close" or "collapse" ? "close" : "open")} {step.Text("target")}",
        UiScrollTo => $"scroll to {step.Text("target")}",
        UiFind => $"look for {step.Text("query")}",
        _ => step.Tool,
    };

    private static string Style(string? style) => style switch
    {
        "heading_1" => "heading 1",
        "heading_2" => "heading 2",
        "heading_3" => "heading 3",
        "normal" => "normal text",
        _ => style ?? "",
    };

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "…";

    /// <summary>"dark_mode" -> "dark mode".</summary>
    private static string Spoken(string? property) => (property ?? "").ToLowerInvariant().Replace('_', ' ');

    private static string Plain(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value?.ToJsonString() ?? "";

    // ---- JSON schema helpers -------------------------------------------------------------------

    private static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Enum(IEnumerable<string> values) =>
        new() { ["type"] = "string", ["enum"] = new JsonArray([.. values.Select(v => (JsonNode?)v)]) };

    private static JsonObject Function(string name, string description, params (string Name, JsonObject Schema, bool Required)[] parameters)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (n, schema, req) in parameters)
        {
            properties[n] = schema;
            if (req) required.Add(n);
        }
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = required,
                    ["additionalProperties"] = false,
                },
            },
        };
    }
}
