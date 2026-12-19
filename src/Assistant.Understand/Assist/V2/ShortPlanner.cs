using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Assist.Context;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Understand.Assist.V2;

/// <summary>One solved request: what was said and the step lines that do it. Core: sent with every request.</summary>
public sealed record ShortExample(string Say, string Steps, bool Core = false);

/// <summary>
/// The short planner (slm.planner: v2, 19 Dec 2026). The first planner sent about 4,500 tokens (25 tool
/// descriptions, long rules, the screen tree) and had the model write tool calls, which took Qwen3.5-4B
/// 2.2 s and was right for 107 of 160 wordings. This one sends 700 to 1,000 tokens: the step words on one
/// page, solved requests as real question and answer turns (the fixed ones first, so the server can reuse
/// what it has read; then the nearest to the words), the app in front, and the controls that fit the words.
/// The model answers one short line per step ("open notepad", "type hello"), and <see cref="Read"/> turns
/// the lines into the same step tools as before, so checking, binding, safety and repair are shared.
/// </summary>
public sealed partial class ShortPlanner(SlmConfig config, SettingsCatalog settings, IReadOnlyList<ShortExample> examples, IReadOnlyList<ShortApp>? apps = null)
{
    /// <summary>Room for the longest plan with some text to type; a one-step answer is about 7 tokens.</summary>
    public const int MaxTokens = 160;

    private readonly Bm25<ShortExample> _near = new(examples.Where(e => !e.Core).Select(e => (e, e.Say)));
    private readonly IReadOnlyList<(string, string)> _core = [.. examples.Where(e => e.Core).Select(e => (Said(e.Say), e.Steps))];
    private readonly IReadOnlyList<ShortApp> _apps = apps ?? [];

    /// <summary>The apps whose own steps go with a request: the one in front and any the words name.</summary>
    private IEnumerable<ShortApp> AppsFor(string heard, ScreenSnapshot? screen) => _apps.Where(a => screen is not null && a.InFront(screen) || a.Named(heard));

    /// <summary>The same on every request.</summary>
    public const string System = """
        You control a Windows PC for someone who cannot use a mouse or keyboard. They speak; you write the steps that do what they said: one step per line, as few as possible, nothing else.

        Steps:
        open NAME - an app, or a folder of theirs (documents, downloads, pictures, music folder); also goes to a window under "Also open", hidden or not, by its app
        minimize NAME (hide it), maximize NAME (fill the screen), restore NAME (restore down, back to its normal size), close NAME (shut it) - that app's window. No NAME: the window in front
        click NAME - press something listed in "On screen", by its exact name
        type TEXT - write the person's words
        keys COMBO - ctrl+t new tab, ctrl+w close tab, ctrl+tab next tab, ctrl+shift+tab previous tab, ctrl+shift+t reopen closed tab, alt+left back, f5 refresh, ctrl+a select all, ctrl+c copy, ctrl+v paste what was copied earlier, ctrl+z undo the last change, ctrl+y redo, ctrl+s save, ctrl+p print, ctrl+f find, ctrl+home top, ctrl+end bottom, ctrl+backspace delete last word, ctrl+e center, enter new line, caps_lock, win+l lock, win+d clears the screen to the desktop, win Start, shift+win+s screenshot
        scroll up N, scroll down N
        style bold, style italic, style underline - the same step turns it on and turns it off
        style bigger, style smaller - the size of the letters in a document (a bigger window is maximize, bigger letters on the screen are settings text size)
        style heading_1, style normal - a title, or back to plain paragraphs
        settings PAGE - open that page of Windows Settings
        volume N, brightness N - 0 to 100, or +10, or -10
        mute on (silence), mute off (they cannot hear it)
        media play_pause, media next, media previous
        switch NAME on, switch NAME off - a Windows switch: dark mode, wifi, bluetooth, night light, battery saver, magnifier and others
        read volume, read brightness - they ask what it is
        calc SUM - work something out
        new_folder NAME, delete NAME, copy NAME, rename NAME > NEW, move NAME > FOLDER - files in File Explorer
        ask QUESTION - they want something done but did not say what or which
        none - a remark, not a request: a complaint, a story, what someone else said or did, how something looks, even when it names something on the screen; or not possible here (shut down, restart, uninstall, erase a disk)

        If what they want is in "On screen", click it. Never add a step they did not ask for: to go to another app just open it, and leave the window in front alone.
        """;

    private static string Said(string words) => $"Said: {words}";

    /// <summary>The example turns: the fixed ones, those of the app in front or named, then the nearest to the words with the best last, never one with the same words.</summary>
    public IReadOnlyList<(string User, string Assistant)> Turns(string heard, ScreenSnapshot? screen = null)
    {
        var self = TextNorm.Simplify(heard);
        var words = TextNorm.Parts(self).ToHashSet(StringComparer.Ordinal);
        words.UnionWith(ScreenTree.Words(heard));
        var near = _near.Top(words, config.ShortExamples, e => TextNorm.Simplify(e.Say) != self);
        return [.. _core, .. AppsFor(heard, screen).SelectMany(a => a.Examples.Select(e => ($"In front: {a.App}\n{Said(e.Say)}", e.Steps))),
            .. near.Reverse().Select(e => (Said(e.Item.Say), e.Item.Steps))];
    }

    /// <summary>
    /// The live part: the app in front, the other open windows (19 Dec 2026, goal bench: "go back to my note" opened
    /// an app called "note"), the text box with the cursor, the steps the app has of its own (data/short-apps.yaml),
    /// the controls that fit the words and no such step covers, and the words last. Not sent, because the answer does
    /// not depend on it: the volume, and what was said before unless the words point back.
    /// </summary>
    /// <param name="after">Lines about a plan under way (what ran, what failed), between the screen and the words.</param>
    public string User(string heard, ScreenSnapshot screen, PipelineState state, string? after = null)
    {
        var sb = new StringBuilder($"In front: {screen.FocusedApp.Name}\n");
        if (OtherWindows(screen) is { Count: > 0 } others) sb.Append($"Also open: {string.Join(", ", others)}\n");
        if (screen.FocusedField is { } field) sb.Append($"Cursor in: {(field.Name.Trim().Length > 0 ? SlmPlanner.Clip(field.Name, ScreenTree.MaxName) : "a text box")}\n");
        foreach (var app in AppsFor(heard, screen)) sb.Append($"{app.App} steps: {string.Join("; ", app.Steps)}\n");
        var controls = Controls(heard, screen);
        if (controls.Count > 0) sb.Append($"On screen: {string.Join(", ", controls)}\n");
        if (state.RecentCommands.Count > 0 && SlmPlanner.PointsBack(heard)) sb.Append($"Said before: {SlmPlanner.Clip(state.RecentCommands[^1], SlmPlanner.MaxNameChars)}\n");
        if (after is { Length: > 0 }) sb.Append(after.TrimEnd()).Append('\n');
        return sb.Append(Said(heard)).ToString();
    }

    /// <summary>For the same words again, after an answer that was not steps.</summary>
    public static string Correction(string answer) =>
        $"You wrote this, which is not made of the steps you have: {Flat(answer)}\nWrite it with the steps, or none.";

    /// <summary>For the same words again, after a plan with fewer steps than the parts said.</summary>
    public static string Missing(string answer, IReadOnlyList<string> parts) =>
        $"You wrote only: {Flat(answer)}\nThey asked for {parts.Count} things: {string.Join("; ", parts)}. Write the steps for all of them, from the first.";

    /// <summary>For a plan that failed part way: only what is left is asked for.</summary>
    public static string Left(IReadOnlyList<string> done, string failed) =>
        $"Already done: {(done.Count == 0 ? "nothing" : string.Join(", ", done))}\nDid not work: {failed}\nWrite only the steps still needed, on the screen as it is now. If it cannot be done: none";

    /// <summary>For a plan that has run (slm.goal_agent): the next steps, or none when it is reached.</summary>
    public static string Next(IReadOnlyList<string> done) =>
        $"Already done: {string.Join(", ", done)}\nIf that is all they asked for, write none. If not, write only the steps still needed.";

    private static string Flat(string answer) => SlmPlanner.Clip(answer.ReplaceLineEndings(" / ").Trim(), 200);

    /// <summary>"Notepad (note.txt)", "Excel (budget, hidden)": the open windows behind the one in front.</summary>
    private static List<string> OtherWindows(ScreenSnapshot screen) =>
        [.. (screen.OpenWindows ?? []).Skip(1).Select(w => (App: w.App, About: string.Join(", ", ((string[])[SlmPlanner.Clip(w.Title, ScreenTree.MaxName), w.Minimized == true ? "hidden" : ""]).Where(a => a.Length > 0)))).Select(w => w.About.Length > 0 ? $"{w.App} ({w.About})" : w.App).Distinct()];

    /// <summary>"Send (button)": up to slm.short_controls of them, the ones that fit the words first chosen, in screen order.</summary>
    private List<string> Controls(string heard, ScreenSnapshot screen)
    {
        var words = ScreenTree.Words(heard);
        var said = TextNorm.Parts(TextNorm.Simplify(heard)).ToHashSet(StringComparer.Ordinal);
        var own = _apps.Where(a => a.InFront(screen)).ToList();
        return [.. screen.Controls
            .Where(c => c.Enabled && c.Name.Trim().Length > 0 && !c.Patterns.Contains(ControlPattern.Window) && !IsWindowButton(c, screen) && Usable(c) && !own.Any(a => a.Covers(c)))
            .Select((c, i) => (Text: $"{SlmPlanner.Clip(c.Name.Trim(), ScreenTree.MaxName)} ({ScreenTree.Role(c)})", Index: i, Score: ScreenTree.Relevance(c, words, said)))
            .DistinctBy(x => x.Text, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Index).Take(config.ShortControls)
            .OrderBy(x => x.Index).Select(x => x.Text)];
    }

    /// <summary>Plain text and layout parts cannot be pressed; text that OCR read off the screen can.</summary>
    private static bool Usable(ControlInfo c) =>
        c.Patterns.Count > 0 ? c.ControlType is not ("Pane" or "ScrollBar" or "List" or "Tree" or "StatusBar" or "Header" or "Group") : c.ControlType != "Text" || c.Source is not null;

    /// <summary>"Minimize", and Calculator's "Minimize Calculator".</summary>
    private static bool IsWindowButton(ControlInfo c, ScreenSnapshot screen)
    {
        var name = c.Name.Trim();
        return WindowButtons.Contains(name) || name.EndsWith(" " + screen.FocusedApp.Name, StringComparison.OrdinalIgnoreCase) && WindowButtons.Contains(name[..^(screen.FocusedApp.Name.Length + 1)]);
    }

    private static readonly HashSet<string> WindowButtons = new(StringComparer.OrdinalIgnoreCase) { "Minimize", "Maximize", "Restore", "Close", "Minimise", "Maximise" };

    /// <summary>The lines of a plan's answer as tool calls; a line that is no step is a call the planner rejects, with its text.</summary>
    public IReadOnlyList<SlmToolCall> Read(string answer, string heard)
    {
        var calls = Read(answer);
        // Typing back nearly all that was said: the model took talk for dictation ("send my love to everyone at home").
        if (calls.Any(c => c.Name == SlmPlanner.TypeText && TypesItAll(c.Arguments?["text"]?.GetValue<string>() ?? "", heard)))
        {
            SlmRepairs.Hit("short planner: typed back the whole sentence, read as none");
            return [];
        }
        // "delete all my files" in a document must not empty the document.
        if (calls.Any(c => Pressed(c, "ctrl+a")) && calls.Any(c => Pressed(c, "delete") || Pressed(c, "backspace") || Pressed(c, "ctrl+delete") || Pressed(c, "ctrl+backspace"))
            && TextNorm.Parts(TextNorm.Simplify(heard)).Any(StoredThings.Contains))
        {
            SlmRepairs.Hit("short planner: deleting files is not emptying the document");
            return [];
        }
        return [.. calls.Select(c => AsSaid(c, heard, calls.Count == 1))];
    }

    private static bool TypesItAll(string text, string heard)
    {
        var said = TextNorm.Parts(TextNorm.Simplify(heard));
        return said.Count > 2 && !SlmPlanner.AsksToWriteThis(heard) && TextNorm.Parts(TextNorm.Simplify(text)).Count >= 0.85 * said.Count;
    }

    private static bool Pressed(SlmToolCall call, string keys) =>
        call.Name == SlmPlanner.PressKeys && SlmPlanner.Keys(call.Arguments?["keys"]?.GetValue<string>()) is { } k && string.Join('+', k) == keys;

    private static readonly HashSet<string> StoredThings = new(StringComparer.Ordinal)
        { "file", "files", "folder", "folders", "drive", "disk", "computer", "laptop", "pc", "photos", "pictures", "documents" };


    /// <summary>
    /// The words decide where they are plain and the model was near: the Settings page they name in full
    /// ("notification settings" answered "settings system"), and hiding or filling the screen rather than another
    /// window step ("hide this window" answered "close word", which would lose work).
    /// </summary>
    private SlmToolCall AsSaid(SlmToolCall call, string heard, bool only)
    {
        var said = TextNorm.Parts(TextNorm.Simplify(heard)).ToHashSet(StringComparer.Ordinal);
        if (call.Name == SlmPlanner.Open && call.Arguments?["target"]?.GetValue<string>() is { } target && settings.Find(target) is { } page
            && settings.Find(heard) is { } named && named != page && named.Uri != "ms-settings:")
        {
            SlmRepairs.Hit("short planner: the Settings page that was named");
            return new SlmToolCall(SlmPlanner.Open, new JsonObject { ["target"] = named.Name }, $"{{\"target\":\"{named.Name}\"}}");
        }
        // "mute the laptop" answered "mute off".
        if (call.Name == SlmPlanner.SystemSet && call.Arguments?["property"]?.GetValue<string>() == "mute" && call.Arguments["value"]?.GetValue<string>() == "off"
            && said.Contains("mute") && !said.Overlaps(["off", "unmute", "un", "stop", "remove", "undo"]))
        {
            SlmRepairs.Hit("short planner: mute means on");
            return new SlmToolCall(call.Name, new JsonObject { ["property"] = "mute", ["value"] = "on" }, "{\"property\":\"mute\",\"value\":\"on\"}");
        }
        if (call.Name == SlmPlanner.Window && call.Arguments is { } args && only && SlmPlanner.Parts(heard).Count <= 1)
        {
            var action = said.Overlaps(HideWords) ? "minimize" : said.Overlaps(FillWords) || said.Contains("screen") && said.Overlaps(["full", "whole", "entire"]) ? "maximize"
                : said.Overlaps(["unminimize", "unminimise"]) ? "open" : null;
            if (action is not null && args["action"]?.GetValue<string>() != action && !said.Overlaps(["close", "quit", "exit"]))
            {
                SlmRepairs.Hit($"short planner: window {action} from the words");
                if (action == "open") return args["app"] is { } app ? new SlmToolCall(SlmPlanner.OpenApp, new JsonObject { ["app"] = app.DeepClone() }, "{}") : call;
                var fixedArgs = (JsonObject)args.DeepClone();
                fixedArgs["action"] = action;
                return call with { Arguments = fixedArgs, RawArguments = fixedArgs.ToJsonString() };
            }
        }
        return call;
    }

    private static readonly string[] HideWords = ["hide", "minimize", "minimise", "shrink", "tuck"];
    private static readonly string[] FillWords = ["maximize", "maximise", "fullscreen"];

    public IReadOnlyList<SlmToolCall> Read(string answer)
    {
        var calls = new List<SlmToolCall>();
        string? last = null;
        foreach (var raw in answer.Replace("</think>", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim().Trim('`').Trim();
            if (line.StartsWith("- ", StringComparison.Ordinal)) line = line[2..].Trim();
            if (line.Length == 0) continue;
            if (Bare(line) is "none") break;
            // The model started over, or wrote the next example.
            if (line.StartsWith("Said:", StringComparison.OrdinalIgnoreCase)) break;
            if (line == last && !Repeats(line)) continue;
            last = line;
            calls.AddRange(Line(line));
        }
        return calls;
    }

    private static string Bare(string text) => text.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>Steps that mean something twice in a row ("keys tab", "volume -10"); "open notepad" twice does not.</summary>
    private static bool Repeats(string line) => line.Split(' ')[0].ToLowerInvariant() is "keys" or "scroll" or "volume" or "brightness" or "type";

    private IEnumerable<SlmToolCall> Line(string line)
    {
        static SlmToolCall Call(string tool, params (string Key, JsonNode? Value)[] args)
        {
            var o = new JsonObject();
            foreach (var (k, v) in args) o[k] = v;
            return new SlmToolCall(tool, o, o.ToJsonString());
        }
        var space = line.IndexOf(' ');
        var verb = (space < 0 ? line : line[..space]).TrimEnd(':').ToLowerInvariant();
        var rest = space < 0 ? "" : line[(space + 1)..].Trim();
        var name = Name(rest);
        // "setting volume 50", "set mute on": the word before the step word.
        if (verb is "setting" or "set" && name.Split(' ')[0].ToLowerInvariant() is "volume" or "brightness" or "mute" or "media") return Line(rest);
        switch (verb)
        {
            case "open" or "go" or "launch" or "start" when name.Length > 0:
                // "open bluetooth settings" is the page; a folder or an app is what its name says.
                if (name.Contains("settings", StringComparison.OrdinalIgnoreCase) || name.Contains(' ') && settings.Find(name) is { } page && page.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return [Page(name)];
                return Folder(name) is { } folder ? [Call(SlmPlanner.Open, ("target", folder))] : [Call(SlmPlanner.OpenApp, ("app", name))];
            case "minimize" or "maximize" or "restore" or "close":
                return IsThis(name) ? [Call(SlmPlanner.Window, ("action", verb))] : [Call(SlmPlanner.Window, ("action", verb), ("app", name))];
            case "click" or "press" when name.Length > 0 && !(verb == "press" && SlmPlanner.Keys(rest) is not null):
                return [Call(SlmPlanner.Click, ("name", name))];
            case "type" or "write" when rest.Length > 0:
                return PointsOnly(rest) ? [Call(SlmPlanner.AskUser, ("question", "What should I write?"))] : [Call(SlmPlanner.TypeText, ("text", Unquoted(rest)))];
            case "keys" or "press" when rest.Length > 0:
                return [KeysCall(rest)];
            case "scroll":
            {
                var amount = Number().Match(rest);
                var direction = rest.StartsWith("up", StringComparison.OrdinalIgnoreCase) ? "up" : "down";
                return amount.Success ? [Call(SlmPlanner.Scroll, ("direction", direction), ("amount", int.Parse(amount.Value, CultureInfo.InvariantCulture)))]
                    : [Call(SlmPlanner.Scroll, ("direction", direction))];
            }
            case "style" when name.Length > 0:
            {
                var style = name.ToLowerInvariant().Replace(" on", "", StringComparison.Ordinal).Replace(" off", "", StringComparison.Ordinal).Trim().Replace(' ', '_');
                return style switch
                {
                    "center" or "centre" => [KeysCall("ctrl+e")],
                    "bullet" or "bullets" or "list" => [KeysCall("ctrl+shift+l")],
                    // Word's own buttons; marked as made from a step word, so they need not share a word with what was said.
                    "bigger" or "larger" => [Call(SlmPlanner.Click, ("name", "Increase Font Size"), (SlmPlanner.RecipeArg, 0))],
                    "smaller" => [Call(SlmPlanner.Click, ("name", "Decrease Font Size"), (SlmPlanner.RecipeArg, 0))],
                    _ => [Call(SlmPlanner.Format, ("style", style))],
                };
            }
            case "settings":
                return [Page(name.Length == 0 ? "settings" : name)];
            case "volume" or "brightness" when Amount().Match(rest) is { Success: true } m:
                return [m.Groups[1].Length > 0
                    ? Call(SlmPlanner.SystemSet, ("property", verb), ("change", m.Groups[1].Value + m.Groups[2].Value))
                    : Call(SlmPlanner.SystemSet, ("property", verb), ("value", int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)))];
            case "volume" when Bare(rest) is "off" or "on":
                return [Call(SlmPlanner.SystemSet, ("property", "mute"), ("value", Bare(rest) == "off" ? "on" : "off"))];
            case "mute" or "unmute":
                return [Call(SlmPlanner.SystemSet, ("property", "mute"), ("value", verb == "unmute" || Bare(rest) == "off" ? "off" : "on"))];
            case "media" when name.Length > 0:
                return [Call(SlmPlanner.SystemSet, ("property", "media"), ("value", Bare(name) switch { "play" or "pause" or "stop" or "play pause" => "play_pause", var other => other }))];
            case "read" when Bare(rest) is "volume" or "brightness":
                return [Call(SlmPlanner.SystemGet, ("property", Bare(rest)))];
            case "switch" or "setting" or "turn" when Switch().Match(rest) is { Success: true } m:
                return SwitchCalls(m.Groups[1].Value.Trim(), m.Groups[2].Value.ToLowerInvariant());
            case "switch" when name.Length > 0:
                return Line("open " + (rest.StartsWith("to ", StringComparison.OrdinalIgnoreCase) ? rest[3..] : rest));
            case "calc" or "calculate" when rest.Length > 0:
                return Bare(rest) == "clear" ? [Call(SlmPlanner.Calculate, ("clear", true))]
                    : Bare(rest) is "standard" or "scientific" or "programmer" or "date" ? [Call(SlmPlanner.Calculate, ("mode", Bare(rest)))]
                    : [Call(SlmPlanner.Calculate, ("expression", rest))];
            case "new_folder" or "delete" or "copy" when name.Length > 0:
                // "copy this", "delete that": what is selected, not a file called "this".
                if (verb != "new_folder" && IsThis(name)) return [KeysCall(verb == "copy" ? "ctrl+c" : "delete")];
                return [Call(SlmPlanner.Files, ("action", verb), ("name", Unquoted(name)))];
            case "rename" or "move" when name.Split('>', 2) is [var from, var to] && from.Trim().Length > 0 && to.Trim().Length > 0:
                return [Call(SlmPlanner.Files, ("action", verb), ("name", Unquoted(from.Trim())), ("to", Unquoted(to.Trim())))];
            case "ask":
                return [Call(SlmPlanner.AskUser, ("question", rest.Length > 0 ? rest : "What should I do?"))];
        }
        // "win+l", "enter", "shift+win+s" without the word keys.
        if ((line.Contains('+') || space < 0) && SlmPlanner.Keys(line) is not null) return [KeysCall(line)];
        return [new SlmToolCall(verb, [], line)];

        SlmToolCall KeysCall(string keys)
        {
            var times = Times().Match(keys);
            var combo = times.Success ? keys[..times.Index].Trim() : keys;
            return times.Success ? Call(SlmPlanner.PressKeys, ("keys", combo), ("times", int.Parse(times.Groups[1].Value, CultureInfo.InvariantCulture)))
                : Call(SlmPlanner.PressKeys, ("keys", combo));
        }

        SlmToolCall Page(string said) => Call(SlmPlanner.Open, ("target", said.Contains("settings", StringComparison.OrdinalIgnoreCase) || settings.Find(said) is not null ? said : said + " settings"));

        // Dark mode has a setting of its own; any other switch is its page in Settings and the switch on it.
        IEnumerable<SlmToolCall> SwitchCalls(string what, string state)
        {
            switch (TextNorm.Simplify(what))
            {
                case "dark mode" or "dark theme" or "dark": return [Call(SlmPlanner.SystemSet, ("property", "dark_mode"), ("value", state))];
                case "light mode" or "light theme": return [Call(SlmPlanner.SystemSet, ("property", "dark_mode"), ("value", state == "on" ? "off" : "on"))];
                case "mute": return [Call(SlmPlanner.SystemSet, ("property", "mute"), ("value", state))];
                case "caps lock": return [KeysCall("caps_lock")];
                case "bold" or "italic" or "underline": return [Call(SlmPlanner.Format, ("style", TextNorm.Simplify(what)))];
            }
            return [Page(what), Call(SlmPlanner.UiToggle, ("target", what), ("state", state))];
        }
    }

    /// <summary>A control or app name without the role the list shows after it ("Send (button)") or quotes.</summary>
    private static string Name(string text) => Unquoted(Role().Replace(text.Trim(), ""));

    private static string Unquoted(string text) =>
        text.Length > 1 && text[0] == '"' && text[^1] == '"' ? text[1..^1].Trim() : text.Trim();

    private static bool IsThis(string name) => TextNorm.Simplify(name) is "" or "it" or "this" or "that" or "this window" or "the window" or "window";

    /// <summary>"type it in": the model repeated a word that only points at the text, so there is no text.</summary>
    private static bool PointsOnly(string text) => TextNorm.Parts(TextNorm.Simplify(text)).All(Pointing.Contains);

    private static readonly HashSet<string> Pointing = new(StringComparer.Ordinal) { "it", "this", "that", "in", "here", "there", "text", "something" };

    private static string? Folder(string name)
    {
        var words = TextNorm.Simplify(name).Replace("my ", "", StringComparison.Ordinal);
        if (words.EndsWith(" folder", StringComparison.Ordinal)) return words[..^" folder".Length];
        return words is "downloads" or "documents" or "pictures" or "videos" ? words : null;
    }

    [GeneratedRegex(@"\s*\((?:button|link|tab|checkbox|radio|slider|combobox|textbox|document|menuitem|treeitem|listitem|text|spinner|splitbutton|togglebutton|menu|item|switch|text box|drop-down|file|folder)\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Role();

    [GeneratedRegex(@"[0-9]+")]
    private static partial Regex Number();

    [GeneratedRegex(@"^([+-]?)\s*([0-9]{1,3})\s*%?$")]
    private static partial Regex Amount();

    [GeneratedRegex(@"\s*x\s*([0-9]{1,2})$", RegexOptions.IgnoreCase)]
    private static partial Regex Times();

    [GeneratedRegex(@"^(.+?)\s+(on|off)$", RegexOptions.IgnoreCase)]
    private static partial Regex Switch();

    private sealed class Row
    {
        public string Say { get; set; } = "";
        public string Steps { get; set; } = "";
        public bool Core { get; set; }
    }

    public static IReadOnlyList<ShortExample> ParseExamples(string yaml) =>
        [.. (new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build().Deserialize<List<Row>>(yaml) ?? [])
            .Where(r => r.Say.Trim().Length > 0 && r.Steps.Trim().Length > 0)
            .Select(r => new ShortExample(r.Say.Trim(), r.Steps.Trim(), r.Core))];

    /// <summary>data/short-examples.yaml next to understand.yaml; none when there is no file.</summary>
    public static IReadOnlyList<ShortExample> LoadExamples(string directory)
    {
        var path = Path.Combine(directory, "short-examples.yaml");
        return File.Exists(path) ? ParseExamples(File.ReadAllText(path)) : [];
    }
}
