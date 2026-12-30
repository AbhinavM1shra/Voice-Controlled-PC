using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

    /// <summary>What system_get reads besides (29 Dec 2026); nothing sets them.</summary>
    public static readonly string[] ReadOnlyProperties = ["battery", "time", "date"];

    /// <summary>The Settings pages open knows (data/settings-catalog.yaml); set by the pipeline.</summary>
    public SettingsCatalog Settings { get; set; } = SettingsCatalog.Empty;

    /// <summary>
    /// 21 Dec 2026: the endings a spoken web address may have ("in" in "amazon dot in"): formatting.yaml
    /// email.tlds. Empty: spoken addresses are left as words (<see cref="Text.SpokenAddress"/>).
    /// </summary>
    public IReadOnlySet<string> WebEndings { get; init; } = new HashSet<string>();

    private static readonly string[] NativeToolNames = [SystemGet, SystemSet, Open, Calculate, Files];

    /// <summary>Phase 3 recipes (slm.recipes): Calculator, as one call the planner expands into steps.</summary>
    public const string Calculate = "calculate";
    /// <summary>Phase 3 recipes (slm.recipes): File Explorer, as one call the planner expands into steps.</summary>
    public const string Files = "files";
    /// <summary>The step and intent arg that asks Block 10 to select a control, never invoke it (the files recipe).</summary>
    public const string SelectOnlyArg = "select_only";

    /// <summary>On click (29 Dec 2026): the row of a list that begins with the name, "Asha Rao See you at six 9:12" for "Asha", in a window that the plan opens first.</summary>
    public const string RowArg = "row";

    /// <summary>A part of a longer request that the grammar knows ("save this and close it"): it stays words until its turn comes (29 Dec 2026).</summary>
    public const string AsSaid = "as_said";

    /// <summary>29 Dec 2026: an order of several that could not be read from its words: the model plans it when its turn comes.</summary>
    public const string AskPart = "ask_part";

    /// <summary>The most steps a plan may have once recipes are expanded (slm.recipes adds room for them).</summary>
    public int PlanLimit => config.Recipes ? config.MaxPlanSteps * 3 : config.MaxPlanSteps;

    // Pattern-typed control tools and ui_find.
    public const string UiInvoke = "ui_invoke";
    public const string UiToggle = "ui_toggle";
    public const string UiSetValue = "ui_set_value";
    public const string UiSelect = "ui_select";
    public const string UiExpand = "ui_expand";
    public const string UiScrollTo = "ui_scroll_to";
    public const string UiFind = "ui_find";

    public static readonly string[] ContextToolNames = [UiInvoke, UiToggle, UiSetValue, UiSelect, UiExpand, UiScrollTo, UiFind];

    // Vision, Week 2 (17 Dec 2026): offered only when the window goes with the request as an image.
    public const string ClickMark = "click_mark";
    public const string ClickPoint = "click_point";

    /// <summary>
    /// OCR text pointing (17 Dec 2026): args.vision on a click_point placed from OCR words. Its
    /// screen_x and screen_y are kept by <see cref="Pin"/>, and it binds as a click at the point,
    /// never as the control that holds it.
    /// </summary>
    public const string TextVision = "text";
    public const string Say = "say";

    public static readonly string[] VisionToolNames = [ClickMark, ClickPoint, Say];

    /// <summary>
    /// Chat (21 Dec 2026, understand.yaml chat:): steps the short planner writes for the parts of a sentence that
    /// are not commands. reply: a question or small talk, answered on the bar by its own request. compose: text the
    /// person wants written, by its own request, then typed. rewrite: the last written text again, changed as asked.
    /// The planner only labels them; it never writes the answer or the text.
    /// </summary>
    public const string Reply = "reply";
    public const string Compose = "compose";
    public const string Rewrite = "rewrite";

    public static readonly string[] ChatToolNames = [Reply, Compose, Rewrite];

    /// <summary>Chat: a rewrite's first step, which takes out the last written text (args.intent_id: the type_text that typed it).</summary>
    public const string RemoveWritten = "remove_written";

    /// <summary>
    /// Vision on demand (17 Dec 2026): offered only on a text-only request when slm.vision.mode is
    /// on_demand. A call means "send me the window"; it is never a step.
    /// </summary>
    public const string Look = "look";

    /// <summary>Phase 3: CATALOG and EXAMPLES for the words heard; set by the pipeline.</summary>
    public Context.Retrieval Retrieval { get; set; } = Context.Retrieval.Empty;

    /// <summary>Phase 3: "volume 20%, not muted, brightness 100%" from the host (cached there), or null.</summary>
    public Func<string?>? SystemStatus { get; set; }

    /// <summary>The planner's system prompt: the step tools, the native tools, then the screen.</summary>
    public string System => NativeSystem(BaseSystem) + ContextSystem + (config.Recipes ? RecipeSystem : "");

    /// <summary>Phase 3 (slm.recipes): when to use calculate and files, with examples.</summary>
    private const string RecipeSystem = """

        Recipe tools (one call does the whole job; use them instead of clicking buttons or files):
        - calculate works anything out in Calculator and leaves the answer showing; it opens Calculator itself.
          Also its mode ("scientific", "programmer" for binary or hex, "standard" for the normal one) and clear.
        - files makes, renames, deletes, copies or moves files and folders in the File Explorer window in front.
        - Not for opening, showing, restoring or closing Calculator or File Explorer: use open_app or window for that.
        Examples:
        "what is 9 times 8" -> calculate(expression="9*8")
        "what's 20 percent of 150" -> calculate(expression="150*20%")
        "add 30 to the number shown" -> calculate(expression="+30")
        "triple that number" -> calculate(expression="*3")
        "i need hex numbers" -> calculate(mode="programmer")
        "wipe the calculator" -> calculate(clear=true)
        "make it the basic calculator again" -> calculate(mode="standard")
        "bring file explorer back up" -> open_app(app="file explorer")
        "make a folder for my receipts" -> files(action="new_folder", name="receipts")
        "call the report file summary instead" -> files(action="rename", name="report", to="summary")
        "bin the test file" -> files(action="delete", name="test")
        "file the budget in a new folder called finance" -> files(action="new_folder", name="finance"), files(action="move", name="budget", to="finance")
        """;

    /// <summary>Vision, Week 2: the system part when the window goes with the request as an image.</summary>
    public string SystemFor(bool vision) => vision ? System + VisionSystem : System;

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
    public JsonArray Tools() => Tools(vision: false);

    /// <summary>Vision, Week 2: the same tools, and click_mark, click_point and say when the model sees the window.</summary>
    public JsonArray Tools(bool vision) => Tools(vision, look: false);

    /// <summary>
    /// Vision on demand: with <paramref name="look"/> (a text-only request), the look tool last, so
    /// the tools before it are the same as ever and the server's cached prefix still fits.
    /// </summary>
    public JsonArray Tools(bool vision, bool look)
    {
        var tools = BaseTools();
        Append(tools, NativeToolList());
        Append(tools, ContextToolList());
        if (config.Recipes) Append(tools, RecipeToolList());
        if (vision) Append(tools, VisionToolList());
        else if (look) tools.Add(LookTool());
        return tools;
    }

    /// <summary>17 Dec 2026: <paramref name="tools"/> without the one called <paramref name="name"/> (a repair that must plan, not ask).</summary>
    public static JsonArray Without(JsonArray tools, string name)
    {
        foreach (var tool in tools.ToList())
            if (tool?["function"]?["name"]?.GetValue<string>() == name) tools.Remove(tool);
        return tools;
    }

    /// <summary>
    /// Phase 1 (slm.tool_subset, off by default): the ui_* tools go only when the screen has a named
    /// control with a pattern they can use; without one they only invite plans that cannot bind.
    /// Off, or no screen: the tools as given.
    /// </summary>
    public JsonArray Subset(JsonArray tools, ScreenSnapshot? screen)
    {
        if (!config.ToolSubset || screen is null) return tools;
        var usable = screen.Controls.Any(c => c.Name.Trim().Length > 0 && c.Patterns.Count > 0 && !c.Patterns.Contains(ControlPattern.Window));
        if (usable) return tools;
        var kept = new JsonArray();
        foreach (var tool in tools)
        {
            var name = tool?["function"]?["name"]?.GetValue<string>();
            if (name is not null && ContextToolNames.Contains(name) && name != UiFind) continue;
            kept.Add(tool!.DeepClone());
        }
        return kept;
    }

    private static JsonArray RecipeToolList() =>
    [
        Function(Calculate, "Work something out in Calculator and leave the answer showing there; or clear it, or change its mode.",
            ("expression", Str("the sum with + - * / and digits, e.g. 12*7, 250/5, 80*15% (15 percent of 80), sqrt(144); start with an operator to go on from the number shown, e.g. +15 or *2"), false),
            ("mode", Enum(["standard", "scientific", "programmer", "date"]), false),
            ("clear", new JsonObject { ["type"] = "boolean", ["description"] = "true to clear what is shown" }, false)),
        Function(Files, "Change files and folders in the File Explorer window in front.",
            ("action", Enum(FileActions), true),
            ("name", Str("the file or folder to act on, or the new folder's name"), true),
            ("to", Str("rename: the new name; move: the folder to move it into"), false)),
    ];

    private static readonly string[] FileActions = ["new_folder", "rename", "delete", "copy", "move"];
    private static readonly string[] CalculatorModes = ["standard", "scientific", "programmer", "date"];

    /// <summary>
    /// Phase 3 recipes (18 Dec 2026, goal bench: file goals 0 of 21, Calculator goals 6 of 30; the
    /// model clicked the file and stopped, or pressed one wrong button): calculate and files calls as
    /// the plain steps that do them, with Calculator's and File Explorer's own keys.
    /// </summary>
    public static IReadOnlyList<PlannedStep> Expand(PlannedStep step)
    {
        static PlannedStep Keys(string keys) => new(PressKeys, new JsonObject { ["keys"] = keys });
        static PlannedStep Type(string text) => new(TypeText, new JsonObject { ["text"] = text });
        static PlannedStep Pick(string name) => new(UiSelect, new JsonObject { ["target"] = name, [SelectOnlyArg] = true });
        var steps = new List<PlannedStep>();
        if (step.Tool == Calculate)
        {
            steps.Add(new(OpenApp, new JsonObject { ["app"] = "calculator" }));
            if (step.Text("mode")?.ToLowerInvariant() is { } mode)
                steps.Add(Keys(mode switch { "scientific" => "alt+2", "programmer" => "alt+4", "date" => "alt+5", _ => "alt+1" }));
            var sum = CalculatorKeys(step.Text("expression"));
            var goesOn = sum is { Length: > 0 } && "+-*/".Contains(sum[0]);
            if (step.Args["clear"] is JsonValue c && c.TryGetValue<bool>(out var clear) && clear || sum is { Length: > 0 } && !goesOn) steps.Add(Keys("escape"));
            if (sum is { Length: > 0 }) steps.Add(Type(sum.EndsWith('=') ? sum : sum + "="));
            SlmRepairs.Hit("recipe: calculate");
            return steps;
        }
        if (step.Tool == Files)
        {
            var name = step.Text("name")!.Trim();
            var to = step.Text("to")?.Trim();
            switch (step.Text("action")?.ToLowerInvariant())
            {
                case "new_folder":
                    steps.AddRange([Keys("ctrl+shift+n"), Type(name), Keys("enter")]);
                    break;
                case "rename" when to is { Length: > 0 }:
                    // F2 selects the name without its extension when extensions show, all of it when they
                    // do not: the new name is typed without the old extension either way.
                    var ext = Path.GetExtension(name);
                    var typed = ext.Length > 0 && to.EndsWith(ext, StringComparison.OrdinalIgnoreCase) || ext.Length == 0 && Path.GetExtension(to).Length is > 1 and <= 5
                        ? Path.GetFileNameWithoutExtension(to) : to;
                    steps.AddRange([Pick(name), Keys("f2"), Type(typed), Keys("enter")]);
                    break;
                case "delete":
                    steps.AddRange([Pick(name), Keys("delete")]);
                    break;
                case "copy":
                    steps.AddRange([Pick(name), Keys("ctrl+c"), Keys("ctrl+v")]);
                    break;
                case "move" when to is { Length: > 0 }:
                    steps.AddRange([Pick(name), Keys("ctrl+x"), Pick(to), Keys("enter"), Keys("ctrl+v"), Keys("alt+up")]);
                    break;
                default:
                    return [];
            }
            SlmRepairs.Hit($"recipe: files {step.Text("action")}");
            return steps;
        }
        return [step];
    }

    /// <summary>The arg that marks a step a recipe made (the goal check does not follow a plan that ends with one).</summary>
    public const string RecipeArg = "recipe";

    private static JsonObject Marked(JsonObject args, int group)
    {
        var a = (JsonObject)args.DeepClone();
        a[RecipeArg] = group;
        return a;
    }

    /// <summary>A step a recipe made: the recipe is the whole job, so the goal check does not follow it.</summary>
    public static bool FromRecipe(PlannedStep step) => RecipeOf(step) is not null;

    private static int? RecipeOf(PlannedStep step) => step.Args[RecipeArg] is JsonValue v && v.TryGetValue<int>(out var g) ? g : null;

    /// <summary>
    /// The steps the model asked for: a recipe's expanded steps count once (19 Dec 2026, goal bench:
    /// "work out 19 times 3 and write the answer in my note" was a calculate alone, three steps once
    /// expanded, so slm.cover_all never asked for the note).
    /// </summary>
    public static int Asked(IReadOnlyList<PlannedStep> steps) =>
        steps.Count(s => !FromRecipe(s)) + steps.Select(RecipeOf).Where(g => g is not null).Distinct().Count();

    /// <summary>
    /// A recipe call's arguments under the names the model reaches for (19 Dec 2026, goal bench: broken
    /// files calls lost "tidy up into archive"): file, folder, target or source as name; new_name,
    /// destination or into as to; create_folder or mkdir as new_folder. Tag ends left in a value
    /// ("archive&lt;/parameter") are cut off.
    /// </summary>
    private static void RecipeArgs(string tool, JsonObject args)
    {
        foreach (var key in args.Select(p => p.Key).ToList())
        {
            if (args[key] is JsonValue v && v.TryGetValue<string>(out var text))
            {
                var cut = text.IndexOf('<');
                var clean = (cut >= 0 ? text[..cut] : text).Trim().Trim('"', '\'', ' ');
                if (clean != text)
                {
                    args[key] = clean;
                    SlmRepairs.Hit($"{tool}: tag cut from an argument");
                }
            }
        }
        void Rename(string to, params string[] from)
        {
            if (args.ContainsKey(to)) return;
            foreach (var f in from)
            {
                if (args[f] is { } value)
                {
                    args.Remove(f);
                    args[to] = value.DeepClone();
                    SlmRepairs.Hit($"{tool}: {f} read as {to}");
                    return;
                }
            }
        }
        if (tool == Files)
        {
            Rename("name", "file", "folder", "target", "source", "item", "file_name", "folder_name", "path", "from");
            Rename("to", "new_name", "destination", "dest", "into", "folder_to", "target_folder", "newname");
            Rename("action", "op", "operation", "command");
            if (args["action"] is JsonValue a && a.TryGetValue<string>(out var action))
            {
                var norm = action.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
                var mapped = norm switch
                {
                    "create_folder" or "mkdir" or "make_folder" or "newfolder" or "new" or "create" or "folder" => "new_folder",
                    "remove" or "trash" or "bin" or "erase" => "delete",
                    "duplicate" => "copy",
                    "move_to" or "move_into" or "put" => "move",
                    "rename_to" => "rename",
                    _ => norm,
                };
                if (mapped != action) args["action"] = mapped;
            }
        }
        else
        {
            Rename("expression", "expr", "sum", "input", "calculation", "formula", "math");
        }
    }

    /// <summary>A sum as Calculator's keyboard takes it: "12 times 7" as 12*7, "sqrt(144)" as 144@; null when nothing is left.</summary>
    public static string? CalculatorKeys(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;
        var e = expression.ToLowerInvariant().Replace("×", "*").Replace("x", "*").Replace("÷", "/").Replace(" times ", "*").Replace("divided by", "/")
            .Replace(" of ", "*").Replace(" plus ", "+").Replace(" minus ", "-").Replace("percent", "%").Replace(" ", "");
        e = global::System.Text.RegularExpressions.Regex.Replace(e, @"(?:sqrt|√|squareroot|root)\(?([0-9.]+)\)?", "$1@");
        e = global::System.Text.RegularExpressions.Regex.Replace(e, @"\^2|²", "q");
        // "80*15%": Calculator's % key works on what came before; 0.15 always means 15 percent.
        e = global::System.Text.RegularExpressions.Regex.Replace(e, @"([0-9]+(?:\.[0-9]+)?)%",
            m => (decimal.Parse(m.Groups[1].Value, global::System.Globalization.CultureInfo.InvariantCulture) / 100m).ToString("0.############", global::System.Globalization.CultureInfo.InvariantCulture));
        var kept = new string([.. e.Where(ch => char.IsDigit(ch) || "+-*/.@q=()".Contains(ch))]);
        return kept.Length == 0 ? null : kept;
    }

    private static JsonObject LookTool() =>
        Function(Look, "Ask to see the screen when the CONTROLS list has nothing that matches what the user means.",
            ("reason", Str("what you need to see"), false));

    /// <summary>slm.vision.point_scale: click_point's x and y run 0 to this across the image; 0, image pixels.</summary>
    private int PointScale => config.Vision.PointScale;

    /// <summary>The click_point tool alone, as the planner offers it (for the aim request).</summary>
    public JsonNode ClickPointTool() =>
        VisionToolList().Single(t => t?["function"]?["name"]?.GetValue<string>() == ClickPoint)!.DeepClone();

    private JsonArray VisionToolList() =>
    [
        Function(ClickMark, "Click the control that has this number on the image.",
            ("number", new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["description"] = "the number drawn on the control" }, true),
            ("label", Str("a few words for what it is, e.g. the blue Send button"), false)),
        Function(ClickPoint, PointScale > 0
                ? $"Click a spot on the image that has no number (a picture, a canvas, an unlabelled icon). x and y run from 0 to {PointScale} across the image's width and height; (0,0) is the top left."
                : "Click a spot on the image that has no number (a picture, a canvas, an unlabelled icon).",
            ("x", new JsonObject { ["type"] = "integer", ["description"] = PointScale > 0 ? $"0 (left edge) to {PointScale} (right edge) across the image" : "image pixels from the left" }, true),
            ("y", new JsonObject { ["type"] = "integer", ["description"] = PointScale > 0 ? $"0 (top edge) to {PointScale} (bottom edge) down the image" : "image pixels from the top" }, true),
            ("label", Str("a few words for what is there"), false)),
        Function(Say, "Answer a question about what is on the screen, in one or two short sentences. Clicks nothing.",
            ("text", Str("the answer"), true)),
    ];

    /// <summary>Vision, Week 2: how to use the image, the same on every request that has one.</summary>
    private string VisionSystem => $"""

        Vision: the image shows the window in front. Each control has a small number drawn at its top left;
        MARKS lists the same numbers with each control's role and name. Use the image to understand what the
        person means by colour, position, order, icons and layout ("the blue button", "the second email",
        "the icon at the top right", "that popup", "the one under Settings").
        - To click a control the person describes, call click_mark with its number. Prefer a number over a name
          when the control has no name, when names repeat, or when the person describes it instead of naming it.
        - Only when nothing numbered is at that spot (a picture, a canvas, an icon with no number), call
          click_point. {(PointScale > 0
            ? $"x and y run from 0 to {PointScale} across the image's width and height, (0,0) top left, ({PointScale},{PointScale}) bottom right."
            : "x and y are image pixels from the top left.")}
        - Something named by how it looks on screen (a gear, icon, button, tab, menu, arrow, tick, checkbox,
          "the X at the top") is clicked with click_mark or click_point, never opened with open().
        - When the person asks about the screen ("what's on my screen", "is it saved", "what does the error say"),
          call say with a short answer and nothing else. Never read out passwords or other private details.
        - Typing, keys, apps and windows work as before.
        "click the blue button at the bottom" -> click_mark(number=23, label="blue Save button")
        "open the second email" -> click_mark(number=41, label="second email in the list")
        "close that popup" -> click_mark(number=7, label="popup's close button")
        "click the bird in the middle of the photo" -> click_point(x={(PointScale > 0 ? PointScale / 2 : 640)}, y={(PointScale > 0 ? PointScale / 2 : 360)}, label="the bird")
        "open the settings gear" -> click_point(x={(PointScale > 0 ? PointScale * 95 / 100 : 1216)}, y={(PointScale > 0 ? PointScale * 6 / 100 : 40)}, label="settings gear")
        "what's on my screen" -> say(text="Word, with a document called Report open.")
        """;

    /// <summary>
    /// Vision, Week 2: the numbered controls as the image shows them, for the user part:
    /// MARKS: 14 button "Send"; 15 list item "Inbox, 3 unread"; ...
    /// </summary>
    public static string MarksPart(ScreenSnapshot screen, SlmImage image)
    {
        var byId = screen.Controls.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var parts = image.Marks
            .Select(n => byId.TryGetValue($"c{n}", out var c) ? $"{n} {RoleOf(c)} \"{Clip(c.Name, MaxControlChars)}\"" : null)
            .OfType<string>()
            .ToList();
        return $"MARKS (numbers on the image): {(parts.Count == 0 ? "none" : string.Join("; ", parts))}\n";
    }

    private static string RoleOf(ControlInfo c)
    {
        var role = c.ControlType.Length == 0 ? "control" : c.ControlType;
        var spaced = new StringBuilder();
        foreach (var ch in role)
        {
            if (char.IsUpper(ch) && spaced.Length > 0) spaced.Append(' ');
            spaced.Append(char.ToLowerInvariant(ch));
        }
        return spaced.ToString();
    }

    /// <summary>
    /// Vision, Week 2: click_mark and click_point as planned on <paramref name="seen"/> (the snapshot
    /// the image was made from) are pinned to what was there: the control's id, name, type and rect,
    /// or the point on screen. A later step runs on a fresh screen, where ids can change.
    /// Null and a problem when a number is not on the image or a point is outside it.
    /// </summary>
    public static IReadOnlyList<PlannedStep>? Pin(IReadOnlyList<PlannedStep> steps, ScreenSnapshot seen, SlmImage image, out string? problem)
    {
        problem = null;
        var pinned = new List<PlannedStep>();
        foreach (var step in steps)
        {
            if (step.Tool == ClickMark)
            {
                var number = step.Number("number")!.Value;
                var control = image.Marks.Contains(number) ? seen.Controls.FirstOrDefault(c => c.Id == $"c{number}") : null;
                if (control is null)
                {
                    problem = $"click_mark {number}: no such number on the image";
                    return null;
                }
                var args = (JsonObject)step.Args.DeepClone();
                args["mark_id"] = control.Id;
                args["mark_snapshot"] = seen.SnapshotId;
                args["mark_name"] = control.Name;
                args["mark_type"] = control.ControlType;
                args["mark_rect"] = new JsonArray([.. control.Rect.Select(v => (JsonNode?)v)]);
                pinned.Add(step with { Args = args });
            }
            else if (step.Tool == ClickPoint && step.Text("vision") == TextVision && step.Number("screen_x") is not null && step.Number("screen_y") is not null)
            {
                // Placed from OCR in screen pixels already: not rounded through the image's scale.
                var args = (JsonObject)step.Args.DeepClone();
                args["area"] = new JsonArray([.. image.Area.Select(v => (JsonNode?)v)]);
                pinned.Add(step with { Args = args });
            }
            else if (step.Tool == ClickPoint)
            {
                if (image.ToScreen(step.Number("x")!.Value, step.Number("y")!.Value) is not { } at)
                {
                    problem = $"click_point ({step.Number("x")}, {step.Number("y")}) is outside the image";
                    return null;
                }
                var args = (JsonObject)step.Args.DeepClone();
                args["screen_x"] = at.X;
                args["screen_y"] = at.Y;
                args["area"] = new JsonArray([.. image.Area.Select(v => (JsonNode?)v)]);
                pinned.Add(step with { Args = args });
            }
            else
            {
                pinned.Add(step);
            }
        }
        return pinned;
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
    /// <param name="most">Most steps, in place of slm.max_plan_steps (a goal's plan, whose switches are two steps each).</param>
    public IReadOnlyList<PlannedStep>? Read(IReadOnlyList<SlmToolCall> calls, out string? problem, int? most = null)
    {
        problem = null;
        var steps = new List<PlannedStep>();
        var tools = Tools(vision: true);
        foreach (var given in calls)
        {
            var raw = CallInName(given);
            // Phase 2: the native tools' own names are not read as the step tools they resemble ("open" is not open_app).
            var named = raw.Name.Trim().ToLowerInvariant();
            // Phase 3: EXAMPLES show "-> none" for words that are not a command; a none() call is that answer, not a broken plan.
            if (named is "none" or "no_action" or "nothing")
            {
                SlmRepairs.Hit("none() read as no plan");
                continue;
            }
            var call = NativeToolNames.Contains(named) || ContextToolNames.Contains(named) || VisionToolNames.Contains(named) || ChatToolNames.Contains(named)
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
            if (call.Name is Calculate or Files) RecipeArgs(call.Name, args);
            var step = new PlannedStep(call.Name, args);
            problem = Check(step);
            if (problem is not null) return null;
            steps.Add(step);
        }
        if (steps.Count > (most ?? config.MaxPlanSteps))
        {
            problem = $"{steps.Count} steps, more than {(most is null ? "slm.max_plan_steps " : "")}{most ?? config.MaxPlanSteps}";
            return null;
        }
        if (steps.Any(s => s.Tool is Calculate or Files))
        {
            var expanded = new List<PlannedStep>();
            var group = 0;
            foreach (var s in steps)
            {
                if (s.Tool is not (Calculate or Files))
                {
                    expanded.Add(s);
                    continue;
                }
                group++;
                expanded.AddRange(Expand(s).Select(e => e with { Args = Marked(e.Args, group) }));
            }
            if (expanded.Count == 0)
            {
                problem = "a recipe call with nothing to do";
                return null;
            }
            return expanded;
        }
        return steps;
    }

    /// <summary>
    /// A call written whole as its name, its arguments empty (19 Dec 2026, goal bench all-on3:
    /// name <c>files(action="new_folder", name="photos")\n&lt;/parameter</c>, arguments {}): the name before
    /// the bracket, and key="value" pairs inside it as the arguments. Other calls are returned as they are.
    /// </summary>
    public static SlmToolCall CallInName(SlmToolCall call)
    {
        var open = call.Name.IndexOf('(');
        if (open <= 0 || (call.Arguments is { Count: > 0 })) return call;
        var name = call.Name[..open].Trim();
        var close = call.Name.LastIndexOf(')');
        var inside = close > open ? call.Name[(open + 1)..close] : call.Name[(open + 1)..];
        var args = new JsonObject();
        foreach (global::System.Text.RegularExpressions.Match m in global::System.Text.RegularExpressions.Regex.Matches(inside,
            @"([A-Za-z_][A-Za-z0-9_]*)\s*[=:]\s*(?:""([^""]*)""|'([^']*)'|([^,\s)]+))"))
        {
            var key = m.Groups[1].Value;
            var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
            if (args.ContainsKey(key)) continue;
            args[key] = value.ToLowerInvariant() switch
            {
                "true" => JsonValue.Create(true),
                "false" => JsonValue.Create(false),
                _ when double.TryParse(value, global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var n) && !value.StartsWith('+') && key is not ("name" or "to" or "text" or "expression" or "target" or "value") => JsonValue.Create(n),
                _ => JsonValue.Create(value),
            };
        }
        if (name.Length == 0 || !name.All(c => char.IsLetterOrDigit(c) || c == '_')) return call;
        SlmRepairs.Hit("call written in its name read");
        return new SlmToolCall(name, args, args.ToJsonString());
    }

    private static JsonObject WithAction(JsonObject? args, string action)
    {
        var a = args ?? [];
        a["action"] = action;
        return a;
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
            "calculator" or "calc" or "compute" => call with { Name = Calculate },
            "file" or "file_op" or "files_op" or "explorer" or "file_explorer" => call with { Name = Files },
            "new_folder" or "create_folder" => call with { Name = Files, Arguments = WithAction(args, "new_folder") },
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
            Format => step.Text("style") is { } s && (Styles.Contains(s) || s is "bigger" or "smaller") ? (step.Text("scope") is null or "that" or "on" or "off" ? null : $"format scope \"{step.Text("scope")}\"") : $"format style \"{step.Text("style")}\"",
            AskUser => Need("question"),
            SystemGet => step.Text("property") is { } gp && (SystemProperties.Contains(gp.ToLowerInvariant()) || ReadOnlyProperties.Contains(gp.ToLowerInvariant())) ? null : $"system_get property \"{step.Text("property")}\"",
            SystemSet => step.Text("property") is not { } sp || !SystemProperties.Contains(sp.ToLowerInvariant()) ? $"system_set property \"{step.Text("property")}\""
                : step.Args["value"] is null && step.Args["change"] is null ? "system_set without value or change" : null,
            Open => Need("target"),
            Calculate => CalculatorKeys(step.Text("expression")) is not null || step.Text("mode") is { } m && CalculatorModes.Contains(m.ToLowerInvariant())
                || step.Args["clear"] is JsonValue cv && cv.TryGetValue<bool>(out var cb) && cb ? null : "calculate without a sum, a mode or clear",
            Files => Need("name") ?? (step.Text("action")?.ToLowerInvariant() is { } fa && FileActions.Contains(fa)
                ? fa is "rename" or "move" && string.IsNullOrWhiteSpace(step.Text("to")) ? $"files {fa} without to" : null
                : $"files action \"{step.Text("action")}\""),
            UiInvoke or UiSelect or UiScrollTo => Need("target"),
            UiToggle => Need("target") ?? (step.Text("state") is null or "on" or "off" ? null : $"ui_toggle state \"{step.Text("state")}\""),
            UiSetValue => Need("target") ?? (step.Args["value"] is null ? "ui_set_value without value" : null),
            UiExpand => Need("target") ?? (step.Text("action") is null or "open" or "close" or "expand" or "collapse" ? null : $"ui_expand action \"{step.Text("action")}\""),
            UiFind => Need("query"),
            ClickMark => step.Number("number") is > 0 ? null : "click_mark without a number",
            ClickPoint => step.Number("x") is not null && step.Number("y") is not null ? null : "click_point without x and y",
            Say => Need("text"),
            Reply => Need("question"),
            Compose => Need("what"),
            Rewrite => Need("how"),
            _ => $"\"{step.Tool}\" is not a step tool",
        };
    }

    /// <summary>
    /// type_text steps whose words were mostly not said are taken out (live bench, 10 Dec: "I want to
    /// attach a file to this" planned typing "Please find attached the file."). Text to type comes from
    /// the person, never from the model. Numbers pass ("six" may come back as 6). A web address, typed or
    /// gone to (go_to_website), is kept when its site's name was said ("YouTube": youtube.com, 16 Dec 2026).
    /// </summary>
    /// <param name="relatedClicks">slm.related_clicks: also leave out clicks on controls unrelated to the words (<see cref="Unrelated"/>).</param>
    /// <param name="screen">The window in front, for the one Enter that needs no words (<see cref="OpensFolderToMoveTo"/>).</param>
    public static IReadOnlyList<PlannedStep> KeepSaid(IReadOnlyList<PlannedStep> steps, string heard, out List<string> dropped, bool relatedClicks = false, bool whole = true, ScreenSnapshot? screen = null)
    {
        // "Open the first video" is that thing of the page and nothing else: with none on the page yet it says so (29 Dec 2026: any key was pressed instead).
        if (whole && screen is not null && steps.Count > 0 && PageItems.Asked(heard) != 0 && WebSteps.IsBrowser(screen) && !steps.Any(s => s.Tool is Click or UiInvoke or AskUser))
        {
            dropped = [.. steps.Select(Describe)];
            SlmRepairs.Hit("one of the page: a click on it, or nothing");
            return [new PlannedStep(Click, new JsonObject { ["name"] = string.Join(' ', TextNorm.Parts(heard).SkipWhile(w => PageItems.Asked(w + " one") == 0)) })];
        }
        var kept = OnlySaid([.. steps.Select(s => Louder(OnTheScreen(s, heard), heard))], heard, out dropped, relatedClicks, whole, screen);
        // "Select everything and make it bold" came back the other way round (29 Dec 2026): only the last text got bold, and then all was selected.
        if (kept is [{ Tool: Format }, { Tool: PressKeys } all] && KeyText(all.Text("keys")) == "ctrl+a") kept = [kept[1], kept[0]];
        // 29 Dec 2026: "is my bluetooth on" opened its page and switched it on.
        kept = V2.GoalRules.NothingSwitched(kept, heard);
        return whole && screen is not null ? WebSteps.Complete(kept, heard, screen) : kept;
    }

    private static IReadOnlyList<PlannedStep> OnlySaid(IReadOnlyList<PlannedStep> steps, string heard, out List<string> dropped, bool relatedClicks, bool whole, ScreenSnapshot? screen)
    {
        var heardWords = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var said = heardWords.ToHashSet(StringComparer.Ordinal);
        dropped = [];
        // 22 Dec 2026: "clean up this folder" planned three deletes. A plan with one nobody asked for is not run at all.
        steps = DeleteRules.OneWay(steps, heard);
        if (DeleteRules.Unasked(steps, heard, screen) is not null)
        {
            SlmRepairs.Hit("plan dropped: a delete that was not asked for");
            dropped.AddRange(steps.Select(Describe));
            return [];
        }
        var kept = new List<PlannedStep>();
        var tabs = (said.Contains("tab") || said.Contains("tabs")) && !said.Contains("window");
        var windowStep = steps.Any(s => s.Tool == Window);
        // The keys the plan presses itself: a tab step it already has is not added again (16 Dec 2026: open_app(chrome)
        // then ctrl+t became two new tabs).
        var planKeys = steps.Where(s => s.Tool == PressKeys).Select(s => KeyText(s.Text("keys"))).OfType<string>().ToHashSet(StringComparer.Ordinal);
        // slm.related_clicks (18 Dec 2026, desktop bench: "show the status bar" lost its click on View):
        // a menu click is kept when a later click in the plan is related to the words.
        var leadsToRelated = new bool[steps.Count];
        for (var i = steps.Count - 2; i >= 0; i--)
            leadsToRelated[i] = leadsToRelated[i + 1] || (IsClick(steps[i + 1]) && !Unrelated(steps[i + 1], said));
        var index = -1;
        foreach (var original in steps)
        {
            index++;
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
                if (!address.Trim().Any(char.IsWhiteSpace) && AddressAsSaid(address, heard) is { } own)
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
                // Only numbers, and none was said (29 Dec 2026: "20" for "make it bigger" took the place of a whole document).
                var numbersOnly = words.Count == 0 && Plain(step.Tool == TypeText ? step.Args["text"] : step.Args["value"]).Any(char.IsDigit) && !NumberWords.AnySaid(heardWords);
                if (numbersOnly || words.Count > 0 && (!WordsSaid(words, said) || words.Count >= 0.85 * said.Count && !AsksToWriteThis(heard)))
                {
                    SlmRepairs.Hit("type_text dropped: words not said");
                    dropped.Add(Describe(step));
                    continue;
                }
            }
            else if (relatedClicks && Unrelated(step, said) && !((leadsToRelated[index] || UiParts.Any(p => Contains(said, p))) && IsMenu(step)))
            {
                SlmRepairs.Hit("click dropped: control not related to the words");
                dropped.Add(Describe(step));
                continue;
            }
            else if (relatedClicks && step.Tool == PressKeys && Keys(step.Text("keys")) is { } saveKeys && string.Join('+', saveKeys) is "ctrl+s" or "ctrl+shift+s"
                && !said.Overlaps(SaveWords))
            {
                // slm.related_clicks (19 Dec 2026, goal bench all-on5: "write a shopping list" pressed Ctrl+S 2 of 3).
                SlmRepairs.Hit("save dropped: not asked for");
                dropped.Add(Describe(step));
                continue;
            }
            else if (step.Tool == PressKeys && Keys(step.Text("keys")) is { } other && (string.Join('+', other) is "ctrl+tab" or "ctrl+shift+tab" && !said.Overlaps(OtherTabWords)
                || string.Join('+', other) == "ctrl+shift+t" && !said.Overlaps(ClosedTabWords)))
            {
                // 29 Dec 2026: "open the third picture" and "open the second question" went to another tab, with nothing like it on the page. "Open the first video", said
                // before the page had come, brought back a window that had been closed days before.
                SlmRepairs.Hit("another tab dropped: not asked for");
                dropped.Add(Describe(step));
                continue;
            }
            else if (relatedClicks && LoneEnter(step, kept, said) && !OpensFolderToMoveTo(step, kept, screen))
            {
                // slm.related_clicks (19 Dec 2026, goal bench: "that calculation took me ages" pressed Enter):
                // Enter on its own, not after typing in this plan, needs a word that asks for it.
                SlmRepairs.Hit("enter dropped: not asked for");
                dropped.Add(Describe(step));
                continue;
            }
            else if (step.Tool is SystemGet or SystemSet && step.Text("property")?.ToLowerInvariant() is { } property
                && PropertyWords.TryGetValue(property, out var named) && !named.Any(c => Contains(said, c))
                && !FromRecipe(step))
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
                && WindowWords.TryGetValue(action, out var cues) && !cues.Any(c => Contains(said, c)) && !(whole && steps.Count == 1 && NamesSaidApp(step, said)))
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

    // ---- Goal fixes (17 Dec 2026, behind slm.related_clicks and slm.cover_all) ----------------

    /// <summary>
    /// "write the meeting is moved to friday" (19 Dec 2026): the first word says the rest is to be written, so
    /// text that is nearly the whole sentence is right, not talk taken for dictation.
    /// </summary>
    public static bool AsksToWriteThis(string heard) =>
        TextNorm.Parts(TextNorm.Simplify(heard)).FirstOrDefault(w => w is not ("please" or "can" or "could" or "you" or "now" or "and" or "then" or "okay" or "just")) is "write" or "type";

    private static readonly string[] SaveWords = ["save", "saved", "saving", "store", "keep", "file"];

    /// <summary>
    /// slm.related_clicks (19 Dec 2026, desktop bench: "turn on night light" turned on "Schedule night light"
    /// 3 of 3): a word in a control's name that narrows it to a side setting (schedule, automatic, timer),
    /// not said, is taken out, so the control the words name is the one matched.
    /// </summary>
    public static IReadOnlyList<PlannedStep> WithoutUnsaidQualifiers(IReadOnlyList<PlannedStep> steps, string heard)
    {
        var said = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return [.. steps.Select(s =>
        {
            var key = s.Tool == Click ? "name" : s.Tool is UiInvoke or UiToggle ? "target" : null;
            if (key is null || s.Text(key) is not { } name) return s;
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            var kept = words.Where(w => !(Qualifiers.Contains(TextNorm.Simplify(w)) && !said.Contains(TextNorm.Simplify(w)))).ToList();
            if (kept.Count == words.Count || kept.Count == 0) return s;
            SlmRepairs.Hit($"control name: \"{name}\" read as \"{string.Join(' ', kept)}\"");
            var a = (JsonObject)s.Args.DeepClone();
            a[key] = string.Join(' ', kept);
            return s with { Args = a };
        })];
    }

    private static readonly HashSet<string> Qualifiers = new(StringComparer.Ordinal) { "schedule", "scheduled", "automatic", "automatically", "auto", "timer" };

    private static readonly HashSet<string> EnterWords = new(StringComparer.Ordinal)
    {
        "enter", "return", "submit", "confirm", "send", "go", "ok", "okay", "run", "search", "equals", "equal",
        "result", "answer", "calculate", "accept", "done", "finish", "next", "continue", "newline", "line",
    };

    /// <summary>press_keys "enter" alone, with no typing before it in the plan and no word that asks for it.</summary>
    public static bool LoneEnter(PlannedStep step, IReadOnlyList<PlannedStep> before, IReadOnlySet<string> said) =>
        step.Tool == PressKeys
        && step.Text("keys")?.Trim().ToLowerInvariant() is "enter" or "return"
        && !before.Any(b => b.Tool is TypeText or UiSetValue)
        && !said.Any(EnterWords.Contains);

    /// <summary>
    /// The one Enter nobody has to say (19 Dec 2026): in File Explorer, inside the recipe that moves a file, right after
    /// the cut file's folder was selected. Every other Enter still needs typing before it or a word that asks for it.
    /// </summary>
    public static bool OpensFolderToMoveTo(PlannedStep step, IReadOnlyList<PlannedStep> before, ScreenSnapshot? screen) =>
        RecipeOf(step) is { } group
        && before.Count >= 2 && before[^1].Tool == UiSelect && RecipeOf(before[^1]) == group
        && before[^2].Tool == PressKeys && before[^2].Text("keys") == "ctrl+x" && RecipeOf(before[^2]) == group
        && before.LastOrDefault(b => b.Tool is OpenApp or SwitchApp) is var opened
        && (opened is null ? IsExplorer(screen?.FocusedApp.Name) : IsExplorer(opened.Text("app")));

    /// <summary>The app whose files and folders the files recipe changes.</summary>
    public static bool IsExplorer(string? app) => "File Explorer".Equals(app, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A click on a named control (click, ui_invoke, ui_toggle, ui_select, ui_expand) that shares no
    /// word with what was said, counting word stems, a few synonyms, and the digits and operators a
    /// calculator's buttons are named for. Goal bench, 17 Dec: "get rid of the old file" clicked
    /// OneDrive's "Start backup" 8 times; "delete all my files" and "yeah that sounds good to me"
    /// clicked "Send". Buttons that only lead on ("More options", "See more") are not judged.
    /// </summary>
    public static bool Unrelated(PlannedStep step, IReadOnlySet<string> said)
    {
        var name = step.Tool switch
        {
            Click => step.Text("name"),
            UiInvoke or UiToggle or UiSelect or UiExpand => Plain(step.Args["target"]),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(name) || FromRecipe(step)) return false; // a recipe names the button, not the person
        var words = TextNorm.Simplify(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !ControlFiller.Contains(w)).ToList();
        if (words.Count == 0 || words.All(LeadsOn.Contains)) return false;
        var heard = new HashSet<string>(said, StringComparer.Ordinal);
        foreach (var w in said)
        {
            if (w.Length > 0 && w.All(char.IsDigit))
            {
                foreach (var d in w) heard.Add(DigitNames[d - '0']);
                heard.Add("equals");
                heard.Add("equal");
            }
            if (Synonyms.TryGetValue(w, out var more)) heard.UnionWith(more);
        }
        return !words.Any(w => w.All(char.IsDigit) ? said.Contains(w) : heard.Any(h => SameStem(w, h)));
    }

    /// <summary>
    /// The window step is on an app the person named (19 Dec 2026: "i don't need the calculator any more" was planned
    /// as close calculator and dropped for want of a word like "close"). As the whole plan it is the model's reading of
    /// the request, not a stray step beside it.
    /// </summary>
    private static bool NamesSaidApp(PlannedStep step, HashSet<string> said) =>
        step.Text("app") is { } app && TextNorm.Simplify(app).Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words && words.All(said.Contains);

    private static bool IsClick(PlannedStep step) => step.Tool is Click or UiInvoke or UiToggle or UiSelect or UiExpand;

    /// <summary>
    /// slm.related_clicks (19 Dec 2026, desktop bench all-on4: "hide the status bar" and "show the status
    /// bar again" passed 1 of 3 each, because each click flipped the setting from wherever the last try
    /// left it): when the words say which way (hide, off, disable / show, on, enable), clicks without a
    /// state get it. A click on a switch then sets it that way, and does nothing when it is already there;
    /// other clicks ignore it.
    /// </summary>
    public static IReadOnlyList<PlannedStep> WithStateFromWords(IReadOnlyList<PlannedStep> steps, string heard) =>
        StateInWords(heard) is not { } state ? steps
            : [.. steps.Select(s => s.Tool is Click or UiInvoke or UiToggle && s.Args["state"] is null
                ? s with { Args = WithState(s.Args, state) } : s)];

    /// <summary>"on" or "off" when the words ask for one of them, else null.</summary>
    public static string? StateInWords(string heard)
    {
        var said = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var off = said.Overlaps(OffWords);
        // "on" alone is too common ("click on Bold"): only with turn, switch or put.
        var on = said.Overlaps(OnWords) || said.Contains("on") && said.Overlaps(["turn", "switch", "put"]);
        return off == on ? null : on ? "on" : "off";
    }

    private static JsonObject WithState(JsonObject args, string state)
    {
        var a = (JsonObject)args.DeepClone();
        a["state"] = state;
        return a;
    }

    private static readonly string[] OffWords = ["hide", "off", "disable", "hidden", "untick", "uncheck"];
    private static readonly string[] OnWords = ["show", "enable", "display", "unhide", "visible"];

    /// <summary>
    /// A step that only gets ready for the work: selects, moves the caret, or opens a menu or "New"
    /// (19 Dec 2026, goal bench all-on4: "make a new folder called reports" clicked New and the goal check
    /// said done; "get rid of everything i wrote" ended at Ctrl+A; "add thanks at the end" at Ctrl+End).
    /// </summary>
    public static bool HalfDone(PlannedStep step) =>
        step.Tool is SelectAll or UiExpand
        || step.Tool == PressKeys && Keys(step.Text("keys")) is { } k && ReadyKeys.Contains(string.Join('+', k))
        || IsClick(step) && step.Tool != UiToggle && (IsMenu(step) || TextNorm.Simplify((step.Tool == Click ? step.Text("name") : Plain(step.Args["target"])) ?? "") is "new" or "new item" or "new menu");

    private static readonly HashSet<string> ReadyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ctrl+a", "ctrl+end", "ctrl+home", "end", "home", "ctrl+shift+end", "ctrl+shift+home", "shift+end", "shift+home",
    };

    /// <summary>
    /// The Calculator mode the words ask for, when they name the calculator and a mode ("put the calculator
    /// back in standard mode", "switch the calculator to scientific"); null otherwise. 19 Dec 2026 (desktop
    /// bench all-on4: both went to system_set media 3 of 3).
    /// </summary>
    public static string? CalculatorModeAsked(string heard)
    {
        var said = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        // A sum to work out ("12 in binary on the calculator") is the model's to plan.
        if (!said.Overlaps(["calculator", "calc", "calculators"]) || said.Any(w => w.Any(char.IsDigit)) || said.Overlaps(DigitNames)) return null;
        string? mode = null;
        foreach (var w in said)
        {
            var m = w switch
            {
                "standard" or "normal" or "basic" or "regular" or "simple" => "standard",
                "scientific" or "science" => "scientific",
                "programmer" or "programming" or "binary" or "hex" or "hexadecimal" => "programmer",
                _ => null,
            };
            if (m is null) continue;
            if (mode is not null && mode != m) return null;
            mode = m;
        }
        return mode;
    }

    /// <summary>calculate(mode) as its steps, marked as a recipe.</summary>
    public static IReadOnlyList<PlannedStep> CalculatorModeSteps(string mode) =>
        [.. Expand(new PlannedStep(Calculate, new JsonObject { ["mode"] = mode })).Select(e => e with { Args = Marked(e.Args, 1) })];

    /// <summary>A click that opens a menu or a ribbon tab (View, File, Format ...), or a ui_expand.</summary>
    private static bool IsMenu(PlannedStep step)
    {
        if (step.Tool == UiExpand) return true;
        var name = step.Tool == Click ? step.Text("name") : Plain(step.Args["target"]);
        var words = TextNorm.Simplify(name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !ControlFiller.Contains(w)).ToList();
        return words.Count is > 0 and <= 2 && words.All(MenuNames.Contains);
    }

    private static readonly HashSet<string> MenuNames = new(StringComparer.Ordinal)
        { "view", "file", "edit", "format", "insert", "tools", "home", "help", "layout", "review", "options", "settings", "more", "page", "design", "data", "window", "share", "menu", "draw", "references", "mailings", "arrange", "sort", "new" };

    private static bool SameStem(string a, string b) =>
        a == b || (a.Length >= 4 && b.Length >= 4 && string.CompareOrdinal(a, 0, b, 0, Math.Max(4, Math.Min(a.Length, b.Length) - 2)) == 0);

    private static readonly string[] DigitNames = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>Words in a control's name that say nothing about what it does.</summary>
    // 19 Dec 2026 (goal bench): "number" alone made "Euler's number" related to "double the number on the calculator".
    private static readonly HashSet<string> ControlFiller = new(StringComparer.Ordinal) { "the", "a", "an", "of", "to", "by", "for", "and", "button", "item", "my", "your", "this", "number", "value", "s" };

    /// <summary>Controls that only open a menu or show more; what follows them is judged instead.</summary>
    private static readonly HashSet<string> LeadsOn = new(StringComparer.Ordinal) { "more", "see", "options", "menu", "open", "navigation", "show", "expand", "dropdown", "settings" };

    /// <summary>What a said word may name on a control (one way: said word to control words).</summary>
    private static readonly Dictionary<string, string[]> Synonyms = new(StringComparer.Ordinal)
    {
        ["rid"] = ["delete", "remove", "trash", "bin", "recycle", "erase"],
        ["remove"] = ["delete", "trash", "recycle"],
        ["erase"] = ["delete", "clear"],
        ["bin"] = ["delete", "trash", "recycle"],
        ["trash"] = ["delete", "recycle"],
        ["wipe"] = ["clear", "delete"],
        ["blank"] = ["clear", "new"],
        ["over"] = ["clear", "new", "divide"],
        ["create"] = ["new", "add"],
        ["make"] = ["new", "create", "add"],
        ["need"] = ["new"],
        ["shut"] = ["close"],
        ["quit"] = ["close", "exit"],
        ["done"] = ["close"],
        ["exit"] = ["close"],
        ["duplicate"] = ["copy"],
        ["times"] = ["multiply"],
        ["multiplied"] = ["multiply"],
        ["double"] = ["multiply", "two"],
        ["plus"] = ["add"],
        ["add"] = ["plus"],
        ["sum"] = ["plus", "add"],
        ["minus"] = ["subtract"],
        ["subtract"] = ["minus"],
        ["less"] = ["minus", "subtract"],
        ["divided"] = ["divide"],
        ["half"] = ["divide", "two"],
        ["root"] = ["square"],
        ["binary"] = ["programmer"],
        ["hex"] = ["programmer"],
        ["normal"] = ["standard"],
        ["basic"] = ["standard"],
        ["whole"] = ["maximize", "maximise"],
        ["full"] = ["maximize", "maximise"],
        ["bigger"] = ["maximize", "maximise"],
        ["hide"] = ["minimize", "minimise"],
        ["louder"] = ["volume"],
        ["quieter"] = ["volume"],
        ["loud"] = ["volume"],
        ["silence"] = ["mute"],
        ["dark"] = ["theme", "mode", "colors", "colours"],
        ["darker"] = ["theme", "dark", "mode", "brightness"],
        ["bright"] = ["brightness"],
        ["rename"] = ["name"],
        ["call"] = ["name"],
        ["called"] = ["name"],
        ["fire"] = ["send"],
        ["shoot"] = ["send"],
        ["dismiss"] = ["close", "cancel"],
        ["cancel"] = ["close"],
        ["enable"] = ["on"],
        ["disable"] = ["off"],
    };

    /// <summary>Words that start a step of their own after "and" ("type hello and save the file").</summary>
    internal static readonly HashSet<string> StepVerbs = new(StringComparer.Ordinal)
    {
        "open", "close", "type", "write", "save", "go", "switch", "show", "turn", "set", "make", "put", "press", "click", "select",
        "copy", "paste", "delete", "minimize", "minimise", "maximize", "maximise", "restore", "mute", "unmute", "play", "pause",
        "search", "find", "start", "launch", "create", "rename", "move", "add", "bring", "take", "send", "scroll", "change",
        "zoom", "undo", "print", "hide", "clear", "empty", "jot", "read",
    };

    /// <summary>
    /// The parts of a request joined by "then", "after that", or "and" before a verb that starts a
    /// step: "start notepad then type hello world and save the file" has three. One part, or none,
    /// for anything else ("milk eggs and bread" is one).
    /// </summary>
    public static IReadOnlyList<string> Parts(string heard)
    {
        var words = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var parts = new List<string>();
        var current = new List<string>();
        void Flush()
        {
            if (current.Count > 0) parts.Add(string.Join(' ', current));
            current.Clear();
        }
        for (var i = 0; i < words.Length; i++)
        {
            var w = words[i];
            var next = i + 1 < words.Length ? words[i + 1] : null;
            if (w == "then" && current.Count > 0) { Flush(); continue; }
            if (w == "and" && next == "then") { Flush(); i++; continue; }
            if (w == "after" && next == "that") { Flush(); i++; continue; }
            if (w == "and" && next is not null && StepVerbs.Contains(next) && current.Count > 0) { Flush(); continue; }
            current.Add(w);
        }
        Flush();
        return parts;
    }

    /// <summary>The extra user-message text that asks for a plan again when it covered fewer parts than were said.</summary>
    public static string Missing(string said, IReadOnlyList<string> parts) =>
        $"YOUR LAST ANSWER (nothing of it has run): {said}\n"
        + PartsLine(parts)
        + "Answer again with the WHOLE plan from part 1: call the functions for EVERY part, in this order, all in this one answer.\n";

    /// <summary>The same for a plan that has run (slm.goal_agent): only the parts left are asked for.</summary>
    public static string MissingAfter(IReadOnlyList<string> parts, IReadOnlyList<string> left) =>
        $"NOT DONE: {string.Join("; ", left)}\n"
        + PartsLine(parts)
        + "The other parts have run. Call the functions for the part that is NOT DONE now, all in this one answer: go to the app it needs, then do it. "
        + "Text to write that comes from an earlier part (an answer, a number) is written out as it is.\n";

    private static string PartsLine(IReadOnlyList<string> parts) =>
        $"IT LEFT PARTS OUT. THE REQUEST HAS {parts.Count} PARTS: {string.Join("; ", parts.Select((p, i) => $"{i + 1}) {p}"))}\n";

    /// <summary>
    /// slm.goal_agent (19 Dec 2026, goal bench all-on6: "work out 19 times 3 and write the answer in my note"
    /// was called reached with the note empty, 2 of 3): the parts of a request of two or more that the steps
    /// run so far have not covered. A part that asks to write something needs typing of its own (a sum typed
    /// into Calculator is not it); else the parts past the number of steps asked for. Opening the app that is
    /// in front now counts as covered, with the steps that opened it.
    /// </summary>
    public static IReadOnlyList<string> PartsLeft(string heard, IReadOnlyList<PlannedStep> steps, string? inFront)
    {
        var parts = Parts(heard);
        if (parts.Count < 2) return [];
        var typed = steps.Any(s => !FromRecipe(s) && (s.Tool == UiSetValue || s.Tool == TypeText && !(s.Text("text") ?? "").TrimEnd().EndsWith('=')));
        if (!typed && parts.Where(AsksToWrite).ToList() is { Count: > 0 } write) return write;
        var front = TextNorm.Simplify(inFront ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool IsFront(string words) => TextNorm.Simplify(words).Split(' ').Any(w => w.Length > 2 && front.Contains(w));
        var need = parts.Where(p => !(GoesTo.Contains(p.Split(' ')[0]) && IsFront(p))).ToList();
        var asked = Asked([.. steps.Where(s => !(s.Tool is OpenApp or SwitchApp && IsFront(s.Text("app") ?? "")))]);
        return asked < need.Count ? [.. need.Skip(asked)] : [];
    }

    private static readonly HashSet<string> GoesTo = new(StringComparer.Ordinal) { "open", "start", "launch", "go", "switch", "bring", "show" };

    /// <summary>A part that asks for words in a text: "write the answer in my note", "note it down", "put 57 in the note".</summary>
    private static bool AsksToWrite(string part)
    {
        var words = part.Split(' ');
        if (words.Any(w => w is "calculator" or "calc")) return false;
        return words.Any(w => w is "write" or "type" or "jot") || words[0] == "note"
            || words.Contains("put") && words.Any(w => w is "in" or "into") && words.Any(w => w is "note" or "notes" or "notepad" or "document" or "text");
    }

    /// <summary>
    /// slm.related_clicks (19 Dec 2026, desktop bench all-on6: "show the status bar again" opened View, then
    /// "repair found nothing", 3 of 3): the last step opened a menu and nothing follows; the item of the open
    /// menu that the words left name, as a click with the state the words say. Null when no word is left, no
    /// item is named well enough, or two fit the same.
    /// </summary>
    public PlannedStep? MenuItemLeft(IReadOnlyList<PlannedStep> done, string heard, ScreenSnapshot screen)
    {
        if (!config.RelatedClicks || done.Count == 0 || !IsClick(done[^1]) || !IsMenu(done[^1])) return null;
        var menu = TextNorm.Simplify((done[^1].Tool == Click ? done[^1].Text("name") : Plain(done[^1].Args["target"])) ?? "").Split(' ');
        var said = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var left = said.Where(w => !LeftFiller.Contains(w) && !StepVerbs.Contains(w) && !OffWords.Contains(w) && !OnWords.Contains(w) && !menu.Contains(w)).ToList();
        if (left.Count == 0) return null;
        var items = screen.Controls.Where(c => c.Enabled && c.ControlType is "MenuItem" or "CheckBox" or "RadioButton"
            && TextNorm.Simplify(c.Name) is { Length: > 0 } n && !n.Split(' ').All(MenuNames.Contains)).FirstOfEachName().ToList();
        var ranked = matcher.Rank(string.Join(' ', left), items);
        if (ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, thresholds.ControlAccept)) return null;
        if (ranked.Count > 1 && ranked[1].Score >= ranked[0].Score) return null;
        var step = new PlannedStep(Click, new JsonObject { ["name"] = ranked[0].Control.Name });
        if (Unrelated(step, said.ToHashSet(StringComparer.Ordinal))) return null;
        SlmRepairs.Hit("menu item from the words left");
        return WithStateFromWords([step], heard)[0];
    }

    private static readonly HashSet<string> LeftFiller = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "my", "this", "that", "it", "again", "please", "can", "could", "would", "will", "you", "i", "want", "need", "to",
        "in", "on", "of", "for", "me", "now", "back", "menu", "and", "let", "lets", "get", "have", "with", "from", "at",
    };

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
    private static readonly HashSet<string> OtherTabWords = new(StringComparer.Ordinal) { "tab", "tabs", "page", "pages", "site", "website", "next", "previous", "other", "another", "switch", "back", "control", "ctrl" };

    private static readonly HashSet<string> ClosedTabWords = new(StringComparer.Ordinal) { "reopen", "closed", "restore", "undo", "back", "again", "recover", "control", "ctrl" };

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
        && (IsWebAddress(Held(c))
            || TextNorm.Simplify(c.Name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("address")));

    /// <summary>17 Dec 2026: a whole region (a page, a pane) with nothing to press on it: not a click target.</summary>
    private static bool IsRegion(ControlInfo control) =>
        control.ControlType is "Document" or "Pane"
        && !control.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.SelectionItem or ControlPattern.ExpandCollapse);

    /// <summary>17 Dec 2026: the steps from <paramref name="index"/> go to a website: Ctrl+L, then a web address typed.</summary>
    public static bool GoesToWebsite(IReadOnlyList<PlannedStep> steps, int index) =>
        index >= 0 && index + 1 < steps.Count && steps[index].Tool == PressKeys && KeyText(steps[index].Text("keys")) == "ctrl+l"
        && IsWebsiteText(steps[index + 1]);

    /// <summary>The text in a box, from its state as it is read: value="google maps", and Google's own search box says collapsed, value="google maps". Null: empty, or not said.</summary>
    public static string? Held(ControlInfo box)
    {
        const string key = "value=";
        var at = box.State?.IndexOf(key, StringComparison.Ordinal) ?? -1;
        return at >= 0 && box.State![(at + key.Length)..].Trim().Trim('"') is { Length: > 0 } text ? text : null;
    }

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
    public static string? AddressAsSaid(string address, string heard)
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
            && !IsWebAddress(Held(c)))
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
        ?? (AddressBar(screen) is { } bar && Held(bar) is null
            ? [
                new(PressKeys, new JsonObject { ["keys"] = "ctrl+l" }),
                new(TypeText, new JsonObject { ["text"] = step.Text("query")!.Trim() }),
                new(PressKeys, new JsonObject { ["keys"] = "enter" }),
            ]
            : null);

    public static IReadOnlyList<PlannedStep>? SearchSteps(PlannedStep step, ScreenSnapshot screen) => SearchBox(screen) is not { } box ? null :
    [
        new(FocusField, new JsonObject { ["name"] = box.Name, [ScreenControlArg] = box.Id }),
        // The words of the search before go: "chess" became "minecraft launcherchess" (29 Dec 2026).
        .. Held(box) is not null ? (PlannedStep[])[new(PressKeys, new JsonObject { ["keys"] = "ctrl+a" })] : [],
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
        ["volume"] = ["volume", "sound", "hear", "loud", "louder", "quiet", "quieter", "softer", "audio", "speaker", "speakers",
            "turn it down", "turn it up", "turn that down", "turn that up", "turn this down", "turn this up"],
        ["mute"] = ["mute", "unmute", "muted", "unmuted", "silence", "sound", "volume", "audio", "hear"],
        ["brightness"] = ["brightness", "bright", "brighter", "dim", "dimmer", "screen", "display", "darker", "lighter"],
        ["dark_mode"] = ["dark", "darker", "darken", "light mode", "light theme", "theme", "lighter"],
        ["media"] = ["music", "song", "songs", "track", "tune", "play", "pause", "resume", "next", "previous", "skip", "playing", "playback", "media", "video", "podcast"],
        ["battery"] = ["battery", "charge", "charged", "charging", "charger", "power", "plugged"],
        ["time"] = ["time", "clock"],
        ["date"] = ["date", "day", "today", "month", "year"],
    };

    /// <summary>Each of them alone: a word of these is no slip for another one ("pause it" is no "paste it").</summary>
    internal static readonly HashSet<string> SystemWords = PropertyWords.Values.SelectMany(w => w).Where(w => !w.Contains(' ')).ToHashSet(StringComparer.Ordinal);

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

    /// <summary>
    /// 29 Dec 2026: a window step is kept when the words are little more than the name of the app ("low's visual studio code"), but
    /// then nothing says that it is this that should happen to it.
    /// </summary>
    public static bool GuessesWindow(PlannedStep step, string heard) =>
        step.Tool == Window && step.Text("action")?.ToLowerInvariant() is { } action && WindowWords.TryGetValue(action, out var cues)
        && TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal) is var said && !cues.Any(c => Contains(said, c));

    private static bool Contains(HashSet<string> said, string cue) =>
        cue.Contains(' ') ? cue.Split(' ').All(said.Contains) : said.Contains(cue);

    /// <summary>press_keys' "times", 1 to 50, or null.</summary>
    public static int? Times(PlannedStep step) => step.Number("times") is int n and > 0 ? Math.Min(n, 50) : null;

    /// <summary>"ctrl+s", "Ctrl + Shift + T", "page_down" to wire key names; null if any part is not a key.</summary>
    public static IReadOnlyList<string>? Keys(string? keys)
    {
        if (keys is null) return null;
        keys = keys.Trim().ToLowerInvariant();
        // 29 Dec 2026: "ctrl++", "ctrl+=" and "ctrl+-", the zoom keys as they are written.
        if (keys.Length > 2 && keys[^2] is '+' or ' ' && keys[^1] is '+' or '=' or '-') keys = $"{keys[..^2]} {(keys[^1] == '-' ? "minus" : "plus")}";
        var words = keys.Replace('+', ' ').Replace('_', ' ').Replace('-', ' ').Replace(',', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? null : KeyNames.Parse(words);
    }

    /// <summary>
    /// slm.related_clicks (19 Dec 2026, desktop bench: Windows' Night light page has no switch, only the button
    /// "Turn on now" / "Turn off now"; all-on6 pressed it twice): a click or toggle with a state on a button
    /// whose name says what pressing it does (<see cref="FlipLabel"/>), bound so that Block 10 presses it only
    /// when the thing is not that way yet. The step names the label itself, in either state ("Turn on now"
    /// while "Turn off now" shows), or the thing: a label naming it ("Hide ruler" for "ruler"), or the one
    /// label on a page that shows the thing's name ("Night light"). Null: not such a step, or not one button.
    /// </summary>
    private BoundStep? BindLabel(PlannedStep step, ScreenSnapshot screen)
    {
        if (!config.RelatedClicks || step.Tool is not (Click or UiInvoke or UiToggle) || step.Text("state")?.ToLowerInvariant() is not ("on" or "off")) return null;
        if ((step.Tool == Click ? step.Text("name") : step.Text("target")) is not { } given) return null;
        var name = ControlName(given);
        var labels = screen.Controls
            .Where(c => !c.Patterns.Contains(ControlPattern.Toggle) && !c.Patterns.Contains(ControlPattern.ExpandCollapse) && c.Patterns.Contains(ControlPattern.Invoke))
            .FirstOfEachName()
            .Select(c => (Control: c, Label: FlipLabel.Parse(c.Name)))
            .Where(c => c.Label is { } l && (l.What.Length == 0 || !l.What.Split(' ').All(LeadsOn.Contains)))
            .ToList();
        if (labels.Count == 0) return null;
        string thing;
        var fit = labels;
        if (FlipLabel.Parse(name) is { } label)
        {
            thing = label.What;
            fit = [.. labels.Where(c => c.Label!.What == thing)];
        }
        else
        {
            thing = string.Join(' ', TextNorm.Simplify(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w is not "the"));
            if (thing.Length == 0 || screen.Controls.Any(c => c.Patterns.Contains(ControlPattern.Toggle) && TextNorm.Simplify(c.Name) == thing)) return null;
            fit = [.. labels.Where(c => c.Label!.What == thing)];
            var words = thing.Split(' ');
            if (fit.Count == 0 && screen.Controls.Any(c => words.All(TextNorm.Simplify(c.Name).Split(' ').Contains)))
                fit = [.. labels.Where(c => c.Label!.What.Length == 0)];
        }
        if (fit.Count != 1) return null;
        var (control, shown) = fit[0];
        var state = step.Text("state")!.ToLowerInvariant();
        SlmRepairs.Hit(shown!.Offers == (state == "on") ? "button named for what it does: pressed for the state asked" : "button named for what it does: already in the state asked");
        return new(IntentAction.Toggle, Targets.Of(control, screen), new JsonObject { ["control_query"] = name, ["match_score"] = 1.0, ["state"] = state, [FlipLabel.Arg] = thing });
    }

    /// <summary>
    /// Window steps on another app get a switch_app first, and the app is taken off ("maximize
    /// chrome" with Claude in front). A window step after a minimise names the minimised app, not
    /// whatever came up instead (field run 10 Dec). Done once, on the screen the plan was made on.
    /// </summary>
    public IReadOnlyList<PlannedStep> AimAtApps(IReadOnlyList<PlannedStep> steps, ScreenSnapshot screen) => AimAtApps(steps, screen, out _);

    /// <summary>
    /// "My mouse pointer is too small" and "the text on my screen is too small" came back as bigger letters, and in Word the selected text grew (29 Dec 2026).
    /// What was named is not in the document: its page of Settings.
    /// </summary>
    private static PlannedStep OnTheScreen(PlannedStep step, string heard)
    {
        if (step.Tool != Format || step.Text("style") is not ("bigger" or "smaller")) return step;
        var said = TextNorm.Parts(heard);
        var page = said.Any(w => w is "mouse" or "pointer" or "cursor") ? "mouse pointer" : said.Any(w => w is "screen" or "display" or "monitor") ? "text size" : null;
        return page is null ? step : new PlannedStep(Open, new JsonObject { ["target"] = page });
    }

    /// <summary>"Turn it up a bit" scrolled up (29 Dec 2026). With nothing else said it is the sound.</summary>
    private static PlannedStep Louder(PlannedStep step, string heard)
    {
        if (step.Tool != Scroll) return step;
        var said = TextNorm.Parts(heard).Where(w => w is not ("please" or "now" or "a" or "little" or "bit" or "some" or "more" or "again" or "lot" or "just" or "can" or "could" or "you")).ToList();
        return said is ["turn", "it" or "that" or "this", "up" or "down"]
            ? new PlannedStep(SystemSet, new JsonObject { ["property"] = "volume", ["change"] = said[2] == "up" ? "+10" : "-10" }) : step;
    }

    private static readonly string[] Editors = ["word", "outlook", "excel", "powerpoint", "onenote", "wordpad", "publisher"];

    /// <summary>
    /// "The text is too small" is about the letters of a document only where there is one; anywhere else it is the size of the text on the whole screen (29 Dec 2026:
    /// with Settings in front it "did not work").
    /// </summary>
    private static PlannedStep LettersOf(PlannedStep step, string? inFront, ScreenSnapshot screen) =>
        step.Tool == Format && step.Text("style") is "bigger" or "smaller" && !(inFront is not null && TextNorm.Parts(inFront).Any(Editors.Contains))
            && !screen.Controls.Any(c => c.Name is "Increase Font Size" or "Grow font")
            ? new PlannedStep(Open, new JsonObject { ["target"] = "text size" }) : step;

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
            var step = LettersOf(AtOpenWindow(steps[index], screen), inFront, screen);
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
                var title = step.Text(OpenWindow.Arg);
                args.Remove("app");
                args.Remove(OpenWindow.Arg);
                if (named is null && inFront is null && minimized is not null) named = minimized;
                if (named is not null && !(inFront is not null && IsApp(named, inFront, screen) && title is null))
                {
                    SlmRepairs.Hit("switch_app added before a window step");
                    var there = new JsonObject { ["app"] = named };
                    if (title is not null) there[OpenWindow.Arg] = title;
                    result.Add(new PlannedStep(SwitchApp, there));
                    inFront = named;
                }
                var action = step.Text("action")!.ToLowerInvariant();
                if (action == "minimize") minimized = inFront;
                if (action is "minimize" or "close") inFront = null;
            }
            else if (step.Tool is Click or UiInvoke && (step.Tool == Click ? step.Text("name") : step.Text("target")) is { } clicked
                && screen.OpenApps?.FirstOrDefault(a => IsApp(clicked, a, screen)) is { } other
                && !(inFront is not null && IsApp(clicked, inFront, screen))
                && !screen.Controls.Any(c => TextNorm.Simplify(c.Name) == TextNorm.Simplify(clicked)))
            {
                // 19 Dec 2026 (goal bench all-on5: "turn the volume down and go back to my note" clicked
                // "Notepad" inside Calculator): a click on an open app's name, with no control by that name, is switching to it.
                SlmRepairs.Hit("click on an app's name read as switch_app");
                moved = true;
                result.Add(new PlannedStep(SwitchApp, new JsonObject { ["app"] = other }));
                inFront = other;
                continue;
            }
            else if (step.Tool is OpenApp or SwitchApp)
            {
                // "show me my sent items" -> open_app(outlook); click: Outlook is in front already, and
                // the step only adds a question. Kept when it is the whole plan.
                if (steps.Count > 1 && inFront is not null && IsApp(step.Text("app")!, inFront, screen) && (step.Text(OpenWindow.Arg) is not { } title || result.Count == 0 && title == screen.OpenWindows?.FirstOrDefault()?.Title))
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

    /// <summary>
    /// 19 Dec 2026 (goal bench: "go back to my note" opened an app called "note"): a name that is no app but fits an
    /// open window, by its app ("note", Notepad) or by every word being in its title ("letter", Word - Letter.docx),
    /// means that window's app. Names of real apps are left as they are.
    /// </summary>
    private PlannedStep AtOpenWindow(PlannedStep step, ScreenSnapshot screen)
    {
        if (step.Tool is not (OpenApp or SwitchApp or Window) || step.Text("app") is not { } app || step.Text(OpenWindow.Arg) is not null || screen.OpenWindows is not { Count: > 0 } windows) return step;
        var name = TextNorm.Simplify(app);
        if (name.Length < 3 || IsKnownApp?.Invoke(name) == true || appAliases.ContainsKey(name) || windows.Any(w => TextNorm.Simplify(w.App) == name)) return step;
        var words = TextNorm.Parts(name);
        var fit = WindowTitles.Listed(app, screen)
            ?? windows.FirstOrDefault(w => TextNorm.Simplify(w.App) is var open && (open.StartsWith(name, StringComparison.Ordinal) || name.StartsWith(open + " ", StringComparison.Ordinal))) // "excel budget", as it is listed
            ?? windows.FirstOrDefault(w => TextNorm.Parts(TextNorm.Simplify(w.Title.Replace('.', ' '))).ToHashSet(StringComparer.Ordinal).IsSupersetOf(words));
        if (fit is null) return step;
        SlmRepairs.Hit("app name read as an open window");
        var args = (JsonObject)step.Args.DeepClone();
        args["app"] = fit.App;
        // 28 Dec 2026: of two Chrome windows, the one they named.
        if (fit.Title.Length > 0 && windows.Count(w => w.App == fit.App) > 1) args[OpenWindow.Arg] = fit.Title;
        return step with { Args = args };
    }

    /// <summary>Whether a simplified name is an app this PC has or the data names.</summary>
    public Func<string, bool>? IsKnownApp { get; init; }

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

    /// <summary>On a press_keys step (29 Dec 2026): these keys bring up a window for what is typed next, or the plan ends (Block 10's PressKeysHandler.OpensArg).</summary>
    public const string OpensArg = "opens";

    /// <summary>On a scroll step (29 Dec 2026): all the way (Block 10's ScrollHandler.ToEndArg).</summary>
    public const string ToEndArg = "to_end";
    /// <summary>"Scroll down ten pages": twentieths of what is seen, as in Block 10's ScrollHandler.</summary>
    private const int MostLines = 200;

    /// <summary>Something to type into.</summary>
    /// <summary>29 Dec 2026: the one control that has this name but for a remark after it: "150%" of "150% (Recommended)".</summary>
    private static ControlInfo? Remarked(string name, IReadOnlyList<ControlInfo> controls)
    {
        var said = LevenshteinControlMatcher.Prepare(name);
        return said.Length > 0 && controls.Where(c => c.Enabled && Remark.Match(c.Name) is { Success: true, Index: > 0 } remark && LevenshteinControlMatcher.Prepare(c.Name[..remark.Index]) == said).ToList() is [var only] ? only : null;
    }

    private static readonly Regex Remark = new(@"\s*\([^()]+\)\s*$", RegexOptions.CultureInvariant);

    internal static bool TakesText(ControlInfo control) => control is { Enabled: true, ControlType: "Edit" or "ComboBox" };

    /// <summary>
    /// The step as Block 10 runs it on <paramref name="screen"/> (captured just before), or the
    /// problem: no control with that name in the window now in front.
    /// </summary>
    public BoundStep? Bind(PlannedStep step, ScreenSnapshot screen, out string? problem)
    {
        problem = null;
        if (BindLabel(step, screen) is { } label) return label;
        switch (step.Tool)
        {
            case OpenApp or SwitchApp:
            {
                var app = step.Text("app")!;
                if (appAliases.TryGetValue(TextNorm.Simplify(app), out var aliased)) app = aliased;
                var window = new JsonObject { ["app"] = app };
                if (step.Text(OpenWindow.Arg) is { } title) window[OpenWindow.Arg] = title;
                return new(step.Tool == OpenApp ? IntentAction.OpenApp : IntentAction.SwitchApp, null, window);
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
            case Click when step.Text(ScreenControlArg) is { } pressed && screen.Controls.FirstOrDefault(c => c.Id == pressed && c.Name == step.Text("name")) is { } found:
                return new(IntentAction.Invoke, Targets.Of(found, screen), new JsonObject { ["control_query"] = found.Name, ["match_score"] = 1.0 });
            case SearchPage:
                problem = "search_page runs as the steps SearchSteps makes of it";
                return null;
            case Click or FocusField:
            {
                var name = ControlName(step.Text("name")!);
                if (step.Args[RowArg] is JsonValue inList && inList.TryGetValue<bool>(out var isRow) && isRow)
                {
                    var rows = RowsOf(name, screen);
                    if (rows is [var row]) return new(IntentAction.Invoke, Targets.Of(row, screen), new JsonObject { ["control_query"] = name, ["match_score"] = 1.0 });
                    problem = rows.Count == 0 ? $"{screen.FocusedApp.Name} shows no chat with {name}" : $"{screen.FocusedApp.Name} shows {rows.Count} chats with {name}";
                    return null;
                }
                // 17 Dec 2026 (live run 14:53): click("amazon") was matched to the web page itself (a Document named
                // "Amazon.com. Spend less. ..."), and clicking it clicks the middle of the page. A region is focused,
                // never clicked.
                var controls = screen.Controls.Where(c => !c.Patterns.Contains(ControlPattern.Window) && (step.Tool == FocusField || !IsRegion(c))).ToList();
                var ranked = matcher.Rank(name, controls);
                // "The first video", unless something is called exactly that.
                if (step.Tool == Click && PageItems.Asked(name) is var place and not 0 && !(ranked.Count > 0 && Score.AtLeast(ranked[0].Score, 1)) && PageItems.Nth(screen, place) is { } item)
                    return new(IntentAction.Invoke, Targets.Of(item, screen), new JsonObject { ["control_query"] = name, ["match_score"] = 1.0 });
                // 29 Dec 2026: a page's search box and the button beside it are both called "Search"; the cursor goes into the box.
                if (step.Tool == FocusField && ranked.Count > 1 && !TakesText(ranked[0].Control)
                    && ranked.TakeWhile(r => Score.AtLeast(r.Score, ranked[0].Score)).FirstOrDefault(r => TakesText(r.Control)) is { } box) ranked = [box];
                if ((ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, thresholds.ControlAccept)) && Bare(name) is { } bare)
                    ranked = matcher.Rank(bare, controls); // "the send button" -> "send"
                if ((ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, thresholds.ControlAccept)) && Remarked(name, controls) is { } remarked) ranked = [new ControlScore(remarked, 1)];
                if (ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, thresholds.ControlAccept))
                {
                    problem = $"no control called \"{name}\" in {screen.FocusedApp.Name}"
                        + (ranked.Count > 0 ? string.Create(CultureInfo.InvariantCulture, $" (nearest: \"{ranked[0].Control.Name}\", {ranked[0].Score:0.00})") : "");
                    return null;
                }
                var control = ranked[0].Control;
                var action = step.Tool == FocusField ? IntentAction.Focus
                    : control.Patterns.Contains(ControlPattern.Toggle) ? IntentAction.Toggle // "click Bold" flips it
                    : IntentAction.Invoke;
                var clickArgs = new JsonObject { ["control_query"] = name, ["match_score"] = Score.Round(ranked[0].Score) };
                if (action == IntentAction.Toggle && step.Text("state") is "on" or "off") clickArgs["state"] = step.Text("state");
                return new(action, Targets.Of(control, screen), clickArgs);
            }
            case TypeText:
            {
                var text = step.Args["text"]!.GetValue<string>();
                return new(IntentAction.TypeText, Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen),
                    new JsonObject { ["text"] = text, ["verbatim"] = text });
            }
            case PressKeys:
            {
                var args = new JsonObject { ["keys"] = new JsonArray([.. Keys(step.Text("keys"))!.Select(k => (JsonNode?)k)]) };
                if (Times(step) is int times and > 1) args["times"] = times;
                if (step.Args[OpensArg] is JsonValue v && v.TryGetValue<bool>(out var opens) && opens) args[OpensArg] = true;
                return new(IntentAction.PressKeys, Targets.FocusedWindow(screen), args);
            }
            case Scroll:
            {
                var args = new JsonObject { ["direction"] = step.Text("direction") };
                if (step.Args[ToEndArg] is JsonValue all && all.TryGetValue<bool>(out var toEnd) && toEnd) args[ToEndArg] = true;
                else if (step.Number("amount") is int n and > 0) args["amount"] = Math.Min(n, MostLines);
                return new(IntentAction.Scroll, Targets.FocusedWindow(screen), args);
            }
            case SelectAll:
                return new(IntentAction.Select, Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen), new JsonObject { ["scope"] = "all" });
            case Format when step.Text("style") is "bigger" or "smaller" && screen.Controls.FirstOrDefault(c => c.Enabled && c.Name == (step.Text("style") == "bigger" ? "Increase Font Size" : "Decrease Font Size")
                    && c.Patterns.Contains(ControlPattern.Invoke)) is { } size && !screen.FocusedApp.Process.StartsWith("winword", StringComparison.OrdinalIgnoreCase) && !screen.FocusedApp.Process.StartsWith("outlook", StringComparison.OrdinalIgnoreCase):
                // Excel and others have a button for it and no key.
                return new(IntentAction.Invoke, Targets.Of(size, screen), new JsonObject { ["control_query"] = size.Name, ["match_score"] = 1.0 });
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
                // "Show me the cheapest ones first" came back as the page "price low to high" of Settings, and a link on the shop's page has that name (29 Dec 2026).
                var bare = string.Join(' ', TextNorm.Parts(TextNorm.Simplify(target)).Where(w => w is not ("settings" or "setting" or "page")));
                if (bare.Length > 3 && Settings.Find(target) is null && matcher.Rank(bare, screen.Controls.Where(c => c.Enabled && c.Patterns.Contains(ControlPattern.Invoke)).ToList()) is [var best, ..]
                    && Score.AtLeast(best.Score, thresholds.ControlAccept))
                    return new(IntentAction.Invoke, Targets.Of(best.Control, screen), new JsonObject { ["control_query"] = bare, ["match_score"] = Score.Round(best.Score) });
                if (page is not null) return new(IntentAction.Open, null, new JsonObject { ["uri"] = page.Uri, ["name"] = page.Name, ["target"] = target });
                var app = appAliases.TryGetValue(TextNorm.Simplify(target), out var aliased) ? aliased : target;
                return new(IntentAction.OpenApp, null, new JsonObject { ["app"] = app });
            }
            case UiInvoke or UiToggle or UiSetValue or UiSelect or UiExpand or UiScrollTo:
                return BindControl(step, screen, out problem);
            case ClickMark:
                return BindMark(step, screen, out problem);
            case ClickPoint:
                return BindPoint(step, screen, out problem);
            default:
                problem = $"{step.Tool} is not a step that runs";
                return null;
        }
    }


    /// <summary>What may be a chat in a list of them: its name, the last words and the time.</summary>
    internal static IEnumerable<ControlInfo> Rows(ScreenSnapshot screen) =>
        screen.Controls.Where(c => c.Enabled && c.ControlType is "DataItem" or "ListItem" && TextNorm.Parts(c.Name).Count > 2);

    /// <summary>The rows of a list of chats that begin with this name.</summary>
    internal static List<ControlInfo> RowsOf(string name, ScreenSnapshot screen)
    {
        var said = TextNorm.Parts(name);
        if (said.Count == 0) return [];
        var rows = Rows(screen).Select(c => (Row: c, Words: TextNorm.Parts(c.Name))).Where(r => r.Words.Count > said.Count).DistinctBy(r => r.Row.Name).ToList();
        var called = rows.Where(r => r.Words.Take(said.Count).SequenceEqual(said)).Select(r => r.Row).ToList();
        // "Aasha", where the list has "Asha": it is asked about before anything is sent.
        var sound = PhoneticKey.Phrase(said);
        return called.Count > 0 || sound.Length < 3 ? called : [.. rows.Where(r => PhoneticKey.Phrase(r.Words.Take(said.Count)) == sound).Select(r => r.Row)];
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
        sb.Append(Retrieval.Part(heard, config.ExampleCount));
        // Phase 1 (slm.recent_commands): left out unless the words point back, so the same words on
        // the same screen give the same request.
        if (config.RecentCommands == RecentCommandsMode.Always || (config.RecentCommands == RecentCommandsMode.WhenReferenced && PointsBack(heard)))
            sb.Append($"RECENT COMMANDS: {(state.RecentCommands.Count == 0 ? "none" : string.Join("; ", state.RecentCommands.Select(c => Clip(c, MaxNameChars))))}\n");
        sb.Append($"HEARD: \"{heard}\"\n");
        return sb.ToString();
    }

    /// <summary>Words that point back at something done or said before ("do that again", "undo it", "the same in Word").</summary>
    public static readonly IReadOnlySet<string> BackWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "again", "that", "it", "this", "those", "them", "same", "undo", "redo", "back", "previous", "last", "before", "too", "also",
        "more", "another", "repeat", "instead", "earlier",
    };

    /// <summary>Whether the words point back (<see cref="BackWords"/>): slm.recent_commands when_referenced.</summary>
    public static bool PointsBack(string heard) => Text.TextNorm.Parts(Text.TextNorm.Simplify(heard)).Any(BackWords.Contains);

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
        // Phase 3 recipes: a file is selected, not opened (Block 10's invoke then uses SelectionItem only).
        if (step.Tool == UiSelect && step.Args[SelectOnlyArg] is JsonValue so && so.TryGetValue<bool>(out var only) && only) args[SelectOnlyArg] = true;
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
                if (action == IntentAction.Toggle && step.Text("state") is "on" or "off") args["state"] = step.Text("state");
                break;
        }
        return new(action, Targets.Of(control, screen), args);
    }
    /// <summary>
    /// Vision, Week 2: a pinned click_mark on the screen now. The same control id on the same
    /// snapshot; on a newer screen, the control with the same name and type nearest where it was, or
    /// an unnamed one of the same type over the same place.
    /// </summary>
    private static BoundStep? BindMark(PlannedStep step, ScreenSnapshot screen, out string? problem)
    {
        problem = null;
        var id = step.Text("mark_id");
        var name = step.Text("mark_name") ?? "";
        var type = step.Text("mark_type") ?? "";
        var rect = step.Args["mark_rect"] is JsonArray r && r.Count == 4 ? r.Select(v => v!.GetValue<int>()).ToArray() : null;
        ControlInfo? control = null;
        if (step.Number("mark_snapshot") == screen.SnapshotId) control = screen.Controls.FirstOrDefault(c => c.Id == id);
        if (control is null && rect is not null)
        {
            var sameType = screen.Controls.Where(c => c.ControlType == type && c.Rect.Count == 4 && !c.Patterns.Contains(ControlPattern.Window)).ToList();
            control = name.Length > 0
                ? sameType.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).OrderBy(c => Distance(c.Rect, rect)).FirstOrDefault()
                : null;
            control ??= sameType.Where(c => Overlap(c.Rect, rect) >= 0.5).OrderByDescending(c => Overlap(c.Rect, rect)).FirstOrDefault();
        }
        var label = step.Text("label") ?? (name.Length > 0 ? name : $"number {step.Number("number")}");
        if (control is null)
        {
            problem = $"\"{label}\" is no longer on screen in {screen.FocusedApp.Name}";
            return null;
        }
        var action = control.Patterns.Contains(ControlPattern.Toggle) ? IntentAction.Toggle : IntentAction.Invoke;
        return new(action, Targets.Of(control, screen), new JsonObject
        {
            ["control_query"] = label,
            ["match_score"] = 1.0,
            ["vision"] = "mark",
        });
    }

    /// <summary>
    /// Vision, Week 2: a click_point. When a numbered control on the screen now holds the point (the
    /// smallest one), it is clicked as a control; otherwise a click at the point (click_number with
    /// args.point), refused by Block 10 if the window moved or another window covers it.
    /// </summary>
    private static BoundStep? BindPoint(PlannedStep step, ScreenSnapshot screen, out string? problem)
    {
        problem = null;
        var x = step.Number("screen_x");
        var y = step.Number("screen_y");
        if (x is null || y is null)
        {
            problem = "click_point was not placed on the screen";
            return null;
        }
        var label = step.Text("label") ?? "that spot";
        var text = step.Text("vision") == TextVision;
        var window = screen.Controls.FirstOrDefault(c => c.Patterns.Contains(ControlPattern.Window));
        // OCR text pointing: a point placed on words is a click there (a caret in a document),
        // never Invoke on the control around it.
        var holder = text ? null : screen.Controls
            .Where(c => !c.Patterns.Contains(ControlPattern.Window) && c.Patterns.Count > 0 && c.Rect.Count == 4 && c.Rect[2] > 0 && c.Rect[3] > 0
                && x >= c.Rect[0] && x < c.Rect[0] + c.Rect[2] && y >= c.Rect[1] && y < c.Rect[1] + c.Rect[3])
            .Where(c => window is null || (double)c.Rect[2] * c.Rect[3] < 0.25 * window.Rect[2] * window.Rect[3]) // not a whole pane
            .OrderBy(c => (double)c.Rect[2] * c.Rect[3])
            .FirstOrDefault();
        if (holder is not null)
        {
            var action = holder.Patterns.Contains(ControlPattern.Toggle) ? IntentAction.Toggle : IntentAction.Invoke;
            return new(action, Targets.Of(holder, screen), new JsonObject { ["control_query"] = label, ["match_score"] = 1.0, ["vision"] = "point" });
        }
        var args = new JsonObject
        {
            ["point"] = new JsonArray(x.Value, y.Value),
            ["name"] = label,
            ["vision"] = text ? TextVision : "point",
        };
        if (step.Args["area"] is JsonArray area) args["window_rect"] = area.DeepClone();
        return new(IntentAction.ClickNumber, null, args);
    }

    private static double Distance(IReadOnlyList<int> a, IReadOnlyList<int> b) =>
        Math.Abs((a[0] + (a[2] / 2.0)) - (b[0] + (b[2] / 2.0))) + Math.Abs((a[1] + (a[3] / 2.0)) - (b[1] + (b[3] / 2.0)));

    /// <summary>Intersection over union of two [x, y, w, h] rects.</summary>
    public static double Overlap(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        var w = Math.Min(a[0] + a[2], b[0] + b[2]) - Math.Max(a[0], b[0]);
        var h = Math.Min(a[1] + a[3], b[1] + b[3]) - Math.Max(a[1], b[1]);
        if (w <= 0 || h <= 0) return 0;
        var inter = (double)w * h;
        return inter / (((double)a[2] * a[3]) + ((double)b[2] * b[3]) - inter);
    }

    /// <summary>"Message body (document)" -> "Message body": the model copies the type CONTROLS shows after a name.</summary>
    public static string ControlName(string name)
    {
        var cut = name.LastIndexOf(" (", StringComparison.Ordinal);
        return cut > 0 && name.EndsWith(')') ? name[..cut].Trim() : name.Trim();
    }

    private static readonly HashSet<string> RoleWords = ["button", "link", "icon", "field", "box", "checkbox", "menu", "option", "item", "control"];

    /// <summary>The name without "on" or "the" before it and a role word after it ("on the send button" -> "send"), or null if nothing came off.</summary>
    internal static string? Bare(string name)
    {
        var words = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var before = words.Count;
        while (words.Count > 1 && words[0].ToLowerInvariant() is "on" or "onto" or "at" or "the") words.RemoveAt(0);
        if (words.Count > 1 && RoleWords.Contains(words[^1].ToLowerInvariant())) words.RemoveAt(words.Count - 1);
        return words.Count < before ? string.Join(' ', words) : null;
    }

    // ---- Reading a plan back -----------------------------------------------------------------

    /// <summary>"Open notepad, type “hello”, then press Ctrl+S": the one question for the whole plan.</summary>
    public static string ReadBack(IReadOnlyList<PlannedStep> steps) => DeleteRules.ReadBack(steps);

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
        Scroll when step.Args[ToEndArg] is JsonValue all && all.TryGetValue<bool>(out var toEnd) && toEnd => step.Text("direction") == "up" ? "scroll to the top" : "scroll to the bottom",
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
        ClickMark => $"click {step.Text("label") ?? step.Text("mark_name") ?? $"number {step.Number("number")}"}",
        ClickPoint => $"click {step.Text("label") ?? "that spot"}",
        Say => $"say “{Shorten(step.Text("text") ?? "")}”",
        Reply => $"answer “{Shorten(step.Text("question") ?? "")}”",
        Compose => $"write {Shorten(step.Text("what") ?? "")}",
        Rewrite => $"rewrite it {Shorten(step.Text("how") ?? "")}",
        RemoveWritten => "take out what I wrote",
        AsSaid or AskPart => step.Text(SlmEscalation.WordsArg) ?? "",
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
