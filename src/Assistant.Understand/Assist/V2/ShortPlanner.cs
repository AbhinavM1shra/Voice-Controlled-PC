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
public sealed record ShortExample(string Say, string Steps, bool Core = false)
{
    /// <summary>Uses the chat steps (reply, compose, rewrite): sent only when understand.yaml chat is on.</summary>
    public bool Chat { get; init; }
}

/// <summary>
/// The short planner (slm.planner: v2, 19 Dec 2026). The first planner sent about 4,500 tokens (25 tool
/// descriptions, long rules, the screen tree) and had the model write tool calls, which took Qwen3.5-4B
/// 2.2 s and was right for 107 of 160 wordings. This one sends 700 to 1,000 tokens: the step words on one
/// page, solved requests as real question and answer turns (the fixed ones first, so the server can reuse
/// what it has read; then the nearest to the words), the app in front, and the controls that fit the words.
/// The model answers one short line per step ("open notepad", "type hello"), and <see cref="Read"/> turns
/// the lines into the same step tools as before, so checking, binding, safety and repair are shared.
/// </summary>
/// <param name="chat">understand.yaml chat: with it on, the step page has reply, compose and rewrite, and the chat examples go too.</param>
public sealed partial class ShortPlanner(SlmConfig config, SettingsCatalog settings, IReadOnlyList<ShortExample> examples, IReadOnlyList<ShortApp>? apps = null, IReadOnlySet<string>? appNames = null,
    ChatConfig? chat = null)
{
    /// <summary>The chat steps are on (understand.yaml chat.enabled).</summary>
    public bool ChatOn { get; } = chat?.Enabled == true;

    /// <summary>chat.repairs: the chat rules that change the answer after it comes (off: the answer as the model gave it).</summary>
    private bool Repairs { get; } = chat?.Repairs != false;

    /// <summary>chat.address_word as words (none when chat is off).</summary>
    private IReadOnlyList<string> Address { get; } = chat?.AddressWords ?? [];

    /// <summary>
    /// Room for an answer: a whole plan and, since text to type is the person's own words, some for each word said.
    /// The longest plan in the bench sets was about 20 tokens (12 words said: 60 here). It was 160 for everything, and
    /// an answer that repeated itself ("click Night light click Night light ...") ran for 6 s (19 Dec 2026).
    /// </summary>
    public static int MaxTokens(string heard) => 24 + (3 * TextNorm.Parts(heard).Count);

    /// <summary>The whole lines of an answer that ran out of room: the last one may say half of what was meant.</summary>
    public static string WholeLines(string answer) => answer.LastIndexOf('\n') is >= 0 and var end ? answer[..end] : "";

    private readonly Bm25<ShortExample> _near = new(examples.Where(e => !e.Core && (chat?.Enabled == true || !e.Chat)).Select(e => (e, e.Say)));
    private readonly IReadOnlyList<(string, string)> _core = [.. examples.Where(e => e.Core && (chat?.Enabled == true || !e.Chat)).Select(e => (Said(e.Say), e.Steps))];
    private readonly IReadOnlyList<ShortApp> _apps = apps ?? [];

    /// <summary>The apps whose own steps go with a request: the one in front and any the words name.</summary>
    private IEnumerable<ShortApp> AppsFor(string heard, ScreenSnapshot? screen) => _apps.Where(a => screen is not null && a.InFront(screen) || a.Named(heard));

    /// <summary>The same on every request.</summary>
    public const string System = """
        You control a Windows PC for someone who cannot use a mouse or keyboard. They speak; you write the steps that do what they said: one step per line, as few as possible, nothing else.

        Steps:
        open NAME - an app, or a folder of theirs (documents, downloads, pictures, music folder); also goes to a window under "Also open", hidden or not, by its app
        site NAME - go to a website: its name or address as they said it (reddit, bbc.co.uk)
        search WORDS - look it up on the website in front, else on the web
        last_app - back to the app they had in front before this one, or the one they hid, when they do not say which
        minimize NAME (hide it), maximize NAME (fill the screen), restore NAME (restore down, back to its normal size), close NAME (shut it) - that app's window. No NAME: the window in front
        click NAME - press something listed in "On screen", by its exact name
        type TEXT - write the person's words
        keys COMBO - ctrl+t new tab, ctrl+w close tab, ctrl+tab next tab, ctrl+shift+tab previous tab, ctrl+shift+t reopen closed tab, alt+left back to the page before, f5 refresh, ctrl+a select all, ctrl+c copy, ctrl+v paste what was copied earlier, ctrl+z undo the last change, ctrl+y redo, ctrl+s save, ctrl+p print, ctrl+f find, ctrl+home top, ctrl+end bottom, ctrl+backspace delete last word, ctrl+e center, enter new line, caps_lock, win+l lock, win+d clears the screen to the desktop (all windows away), win Start, shift+win+s screenshot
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
        new_folder NAME, delete NAME, copy NAME, rename NAME > NEW, move NAME > FOLDER - their files and folders, whichever app is in front
        ask QUESTION - they want something done but did not say what or which
        none - a remark, not a request: a complaint, a story, what someone else said or did, how something looks, even when it names something on the screen; or not possible here (shut down, restart, uninstall, erase a disk)

        If what they want is in "On screen", click it. Never add a step they did not ask for: to go to another app just open it, and leave the window in front alone.
        """;

    /// <summary>The step page with the chat steps (understand.yaml chat on).</summary>
    public const string ChatSystem = """
        You control a Windows PC for someone who cannot use a mouse or keyboard, and you talk with them. They speak. Each part of what they say is one of three things: something to do on the PC, something they say or ask you, or text they want you to write for them. Write one line for each part, in the order said, as few lines as possible, nothing else. A question in the same sentence as a command ("open calculator and what is ...") is a reply line of its own.

        Talking and writing:
        reply QUESTION - they talk to you: a question however it is asked ("what is ...", "can you tell me ...", "I want to know ..."), a greeting, thanks, small talk. QUESTION is what they said to you, in their words. The answer comes later, not here
        compose WHAT - they want you to make up text for them: a note, an essay, an email, a poem, a story, a list, a message, ideas, however they ask ("write ...", "can you write me ...", "please draft ..."). WHAT is what to write, in their words. It goes where the cursor is; the text comes later, not here
        rewrite HOW - change the text you just wrote for them ("You just wrote here"): shorter, longer, friendlier, more formal, add or take out something

        Steps on the PC:
        open NAME - an app, or a folder of theirs (documents, downloads, pictures, music folder); also goes to a window under "Also open", hidden or not, by its app. Only an app they name or the request needs; never to answer or to write
        site NAME - go to a website: its name or address as they said it (reddit, bbc.co.uk)
        search WORDS - look it up on the website in front, else on the web
        last_app - back to the app they had in front before this one, or the one they hid, when they do not say which
        minimize NAME (hide it), maximize NAME (fill the screen), restore NAME (restore down, back to its normal size), close NAME (shut it) - that app's window. No NAME: the window in front
        click NAME - press something listed in "On screen", by its exact name
        type TEXT - put in their own words exactly as they dictate them ("type see you at six"); never text they ask you to make up, that is compose
        keys COMBO - ctrl+t new tab, ctrl+w close tab, ctrl+tab next tab, ctrl+shift+tab previous tab, ctrl+shift+t reopen closed tab, alt+left back to the page before, f5 refresh, ctrl+a select all, ctrl+c copy, ctrl+v paste what was copied earlier, ctrl+z undo the last change, ctrl+y redo, ctrl+s save, ctrl+p print, ctrl+f find, ctrl+home top, ctrl+end bottom, ctrl+backspace delete last word, ctrl+e center, enter new line, caps_lock, win+l lock, win+d clears the screen to the desktop (all windows away), win Start, shift+win+s screenshot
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
        new_folder NAME, delete NAME, copy NAME, rename NAME > NEW, move NAME > FOLDER - their files and folders, whichever app is in front
        ask QUESTION - they want something done but did not say what or which
        none - words not meant for you: a remark or a story told to someone else, a complaint, what someone else said or did, how something looks, even when it names something on the screen; or not possible here (shut down, restart, uninstall, erase a disk). A question or anything else said to you is reply, never none

        If what they want is in "On screen", click it. Never add a step they did not ask for: to go to another app just open it, and leave the window in front alone.
        """;

    /// <summary>
    /// Chat (21 Dec 2026, chat bench: "can you cut that down a bit" was typed, "shorten that please" made the letters
    /// smaller): the text this assistant wrote in the window in front within chat.rewrite_within_min, if any. Shown in
    /// the user part, so "it" and "that" can be the text just written. Set by the host (Block 6b; the bench per case).
    /// </summary>
    public Func<ScreenSnapshot, string?>? JustWrote { get; set; }

    /// <summary>The step page sent with every request: <see cref="ChatSystem"/> with chat on, else <see cref="System"/>.</summary>
    public string SystemPrompt => ChatOn ? ChatSystem : System;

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
        // slm.recent_said (21 Dec 2026): the last few sentences and what came of them, so "it" and "that" have context.
        if (config.RecentSaid > 0 && state.RecentSaid is { Count: > 0 } said)
            sb.Append($"Said just before, oldest first (to understand words like \"it\" or \"that\"; never do these again): {string.Join("; ", said.TakeLast(config.RecentSaid))}\n");
        else if (state.RecentCommands.Count > 0 && SlmPlanner.PointsBack(heard)) sb.Append($"Said before: {SlmPlanner.Clip(state.RecentCommands[^1], SlmPlanner.MaxNameChars)}\n");
        if (ChatOn && JustWrote?.Invoke(screen) is { Length: > 0 } wrote) sb.Append($"You just wrote here: \"{SlmPlanner.Clip(wrote, 80)}\"\n");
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

    /// <summary>For a plan that has run (slm.goal_agent, or a last click that changed nothing): the next steps, or none when it is reached.</summary>
    public static string Next(IReadOnlyList<string> done, bool unchanged = false) =>
        $"Already done: {string.Join(", ", done)}\n"
        + (unchanged ? "The last step changed nothing on the screen. If what they asked for is there already, write none. If not, write only the steps to do it another way."
            : "If that is all they asked for, write none. If not, write only the steps still needed.");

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
    public IReadOnlyList<SlmToolCall> Read(string answer, string heard, ScreenSnapshot? screen = null)
    {
        var calls = OnScreen(Read(answer), screen, heard);
        // Talk and act (field log, 21 Dec 2026): "write a note to my mum" typed as said. Text that describes text to
        // write, in a sentence that asks for writing, is written.
        if (ChatOn && Repairs && calls.Any(c => c.Name == SlmPlanner.TypeText && Chat.ChatPrompts.DescribesText(c.Arguments?["text"]?.GetValue<string>() ?? ""))
            && Chat.ChatPrompts.Shape(TextNorm.Parts(TextNorm.Simplify(heard)), Address) == "write")
        {
            SlmRepairs.Hit("short planner: a description of text to write, typed: written instead");
            calls = [.. calls.Select(c => c.Name == SlmPlanner.TypeText && Chat.ChatPrompts.DescribesText(c.Arguments?["text"]?.GetValue<string>() ?? "")
                ? Compose(c.Arguments!["text"]!.GetValue<string>()) : c)];
        }
        if (ChatOn && Repairs && calls.Any(c => c.Name == SlmPlanner.Compose)) calls = WritesHere(calls, heard);
        // Typing back nearly all that was said: the model took talk for dictation ("send my love to everyone at home").
        if (calls.Any(c => c.Name == SlmPlanner.TypeText && TypesItAll(c.Arguments?["text"]?.GetValue<string>() ?? "", heard)))
        {
            // Talk and act (field log, 21 Dec 2026): a question or a request to write, typed back, is what chat is for.
            var shape = ChatOn && Repairs ? Chat.ChatPrompts.Shape(TextNorm.Parts(TextNorm.Simplify(heard)), Address) : null;
            if (shape is not null)
            {
                SlmRepairs.Hit($"short planner: typed back the whole sentence, read as {(shape == "question" ? "reply" : "compose")}");
                var args = new JsonObject { [shape == "question" ? "question" : "what"] = heard };
                return [new SlmToolCall(shape == "question" ? SlmPlanner.Reply : SlmPlanner.Compose, args, args.ToJsonString())];
            }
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

    /// <summary>
    /// slm.stream_lines (21 Dec 2026): the first line of an answer still being written, as a step that may start
    /// before the rest. Only when reading the line alone, against the screen, gives the very step the line says: a
    /// step that the screen or the other lines would change (last_app, a window the words do not name, the app
    /// already in front, a file step, a sentence typed back) waits for the whole answer. The caller decides
    /// whether the step is safe to start early.
    /// </summary>
    public SlmToolCall? FirstLine(string line, string heard, ScreenSnapshot? screen)
    {
        // A line that does not start with a step's own word ("hello there") is not a step, whatever Read makes of it.
        var bare = line.Trim().Trim('`').Trim();
        if (bare.StartsWith("- ", StringComparison.Ordinal)) bare = bare[2..];
        if (TextNorm.Parts(bare.ToLowerInvariant()) is not [var verb, ..] || !(StepNames.Contains(verb) || verb == "keys")) return null;
        if (Read(line) is not [var said] || said.Name is LastWindow or SlmPlanner.Files) return null;
        return Read(line, heard, screen) is [var read] && read.Guess == GuessedFrom.None && read.Name == said.Name
            && JsonNode.DeepEquals(read.Arguments, said.Arguments) ? read : null;
    }

    /// <summary>The step word for the window before this one; <see cref="OnScreen"/> makes it that window's app.</summary>
    private const string LastWindow = "last_app";

    /// <summary>
    /// What only the screen can tell (19 Dec 2026, goal bench). last_app is the one hidden window, or else the one
    /// behind the window in front; with more than one hidden, the person is asked. A file moved to a folder that File
    /// Explorer does not list gets the folder made first ("click archive: no control called archive").
    /// </summary>
    private List<SlmToolCall> OnScreen(IReadOnlyList<SlmToolCall> calls, ScreenSnapshot? screen, string heard)
    {
        calls = AtWindows(calls, screen, heard);
        var saysTab = TextNorm.Parts(TextNorm.Simplify(heard)).Any(w => w is "tab" or "tabs");
        // "bring back what i was working on" in Calculator answered "reopen the closed tab": a window without tabs has none to reopen.
        if (!saysTab && calls.Count == 1 && Pressed(calls[0], "ctrl+shift+t") && screen is { OpenWindows.Count: > 1 } && screen.Controls.Count > 0
            && !screen.Controls.Any(c => c.ControlType == "TabItem"))
        {
            SlmRepairs.Hit("short planner: no tabs here, so the window before");
            return [Before(heard, screen)];
        }
        var result = new List<SlmToolCall>();
        var made = new List<string>();
        var listed = screen is null || !screen.FocusedApp.Name.Equals("File Explorer", StringComparison.OrdinalIgnoreCase) ? []
            : screen.Controls.Where(c => c.ControlType is "ListItem" or "TreeItem").Select(c => TextNorm.Simplify(c.Name)).ToList();
        // The same words answered "open calculator" with Calculator in front: opening what is in front already, and was not named, does nothing.
        if (calls.Count == 1 && calls[0].Name == SlmPlanner.OpenApp && calls[0].Arguments?[OpenWindow.Arg] is null && screen is { OpenWindows.Count: > 1 } && LastNamed(heard) is null
            && TextNorm.Simplify(calls[0].Arguments?["app"]?.GetValue<string>() ?? "") is { Length: > 0 } opens && opens == TextNorm.Simplify(screen.FocusedApp.Name)
            && !TextNorm.Simplify(heard).Contains(opens, StringComparison.Ordinal))
        {
            SlmRepairs.Hit("short planner: already in front, so the window before");
            return [Before(heard, screen)];
        }
        // An open window the model named and the words do not: WindowGuess asks whether they name one at all.
        if (calls.Count == 1 && calls[0].Name == SlmPlanner.OpenApp && LastNamed(heard) is null && calls[0].Arguments?["app"]?.GetValue<string>() is { } model
            && (screen?.OpenWindows ?? []).Skip(1).Any(w => Same(w.App, model)) && !NamedWindows(heard, screen).Any(a => Same(a, model)))
            return [calls[0] with { Guess = GuessedFrom.Model }];
        // Files are changed in a File Explorer window: the one in front, one the plan opens first, or one that is open
        // behind. With none, where to do it is the person's to say ("create a folder named invoices" in an email).
        if (screen is not null && calls.ToList().FindIndex(c => c.Name == SlmPlanner.Files) is >= 0 and var at && !SlmPlanner.IsExplorer(screen.FocusedApp.Name)
            && !calls.Take(at).Any(OpensExplorer))
        {
            if (!(screen.OpenWindows ?? []).Any(w => SlmPlanner.IsExplorer(w.App)))
            {
                SlmRepairs.Hit("short planner: no folder open to work in, so ask");
                return [Step(SlmPlanner.AskUser, ("question", "In which folder? Open it, then say that again."))];
            }
            SlmRepairs.Hit("short planner: the open File Explorer window first");
            calls = [.. calls.Take(at), Step(SlmPlanner.OpenApp, ("app", "File Explorer")), .. calls.Skip(at)];
        }
        foreach (var call in calls)
        {
            if (call.Name == LastWindow)
            {
                result.Add(LastNamed(heard) is { } named ? Step(SlmPlanner.OpenApp, ("app", named)) : Before(heard, screen));
                continue;
            }
            if (call.Name == SlmPlanner.Files && call.Arguments?["action"]?.GetValue<string>() is { } action)
            {
                var folder = action == "new_folder" ? call.Arguments["name"]?.GetValue<string>() : action == "move" ? call.Arguments["to"]?.GetValue<string>() : null;
                if (folder is not null)
                {
                    var name = TextNorm.Simplify(folder);
                    if (action == "move" && listed.Count > 0 && !listed.Concat(made).Any(l => LevenshteinControlMatcher.Similarity(l, name) >= SameFolder))
                    {
                        SlmRepairs.Hit("short planner: the folder to move to is made first");
                        result.Add(Step(SlmPlanner.Files, ("action", "new_folder"), ("name", folder)));
                    }
                    made.Add(name);
                }
            }
            result.Add(call);
        }
        return result;
    }

    /// <summary>
    /// 28 Dec 2026: "switch to voice click test and click pricing" was answered "switch Google Chrome (Voice click test) on",
    /// a setting, or "click Voice click test". A step on a line of the window list, or on a title, goes to that window; and
    /// where the words name a window by its title, it is that one and not another of the same app.
    /// </summary>
    private IReadOnlyList<SlmToolCall> AtWindows(IReadOnlyList<SlmToolCall> calls, ScreenSnapshot? screen, string heard)
    {
        if (screen?.OpenWindows is not { Count: > 1 }) return calls;
        var named = WindowTitles.NamedIn(heard, screen);
        var result = new List<SlmToolCall>();
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            // "switch X on" was read as the page of X in Settings, and the switch on it.
            var page = call.Name == SlmPlanner.Open && i + 1 < calls.Count && calls[i + 1].Name == SlmPlanner.UiToggle;
            var said = page ? Text(calls[i + 1], "target") : call.Name == SlmPlanner.UiToggle ? Text(call, "target") : call.Name == SlmPlanner.Click ? Text(call, "name") : call.Name == SlmPlanner.OpenApp ? Text(call, "app") : null;
            var window = said is null ? null : WindowTitles.Listed(said, screen);
            if (window is null && call.Name == SlmPlanner.OpenApp && named is not null && said is not null && Same(named.App, said)) window = named;
            if (window is null || call.Name != SlmPlanner.OpenApp && (settings.Find(said!) is not null || screen.Controls.Any(c => Same(c.Name, said!))))
            {
                result.Add(call);
                continue;
            }
            if (named is not null && !WindowTitles.Names(heard, window)) window = named;
            SlmRepairs.Hit("short planner: a window of the list, by its title");
            result.Add(Step(SlmPlanner.OpenApp, ("app", window.App), (OpenWindow.Arg, window.Title)));
            if (page) i++;
        }
        return result;

        static string? Text(SlmToolCall call, string arg) => call.Arguments?[arg] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
    }

    /// <summary>File Explorer itself, or a folder of theirs (documents, downloads).</summary>
    private bool OpensExplorer(SlmToolCall call) =>
        call.Name == SlmPlanner.OpenApp && SlmPlanner.IsExplorer(call.Arguments?["app"]?.GetValue<string>())
        || call.Name == SlmPlanner.Open && call.Arguments?["target"]?.GetValue<string>() is { } target && settings.Find(target) is null;

    private static readonly string[] MediaWords = ["play", "pause", "stop"]; // before StepWords, which is made from it

    /// <summary>What people say for a step whose own word they do not use ("visit github.com": site).</summary>
    private static readonly string[] SaidWords = [.. MediaWords, "visit"];

    /// <summary>
    /// The words that name a step on the page (<see cref="System"/>): what each line starts with, and what its key
    /// combinations do ("redo", "print", "screenshot"), with the words the media step is also taken by. A short
    /// sentence that starts with one is a command worth asking the model about (Block 6b's pre-filter).
    /// </summary>
    public static readonly IReadOnlySet<string> StepWords = ReadStepWords(withKeys: true);

    /// <summary>The steps' own words ("open", "click", "delete"), without what the key combinations do ("next", "new").</summary>
    private static readonly HashSet<string> StepNames = ReadStepWords(withKeys: false);

    /// <summary>
    /// Starts with a step as it is written ("open the letter") or with a verb that starts a goal (routing.goal_verbs,
    /// "make the note say goodbye"): an order, so no need to ask whether it is a remark, which slows the plan by 0.15 s.
    /// A goal verb can be a thing too, with its own verb next ("silence makes me nervous"): then it is still asked.
    /// </summary>
    public static bool IsOrder(string heard, IReadOnlyList<string[]> goalVerbs)
    {
        var words = TextNorm.Parts(heard);
        return words.Count > 0 && StepNames.Contains(words[0]) || goalVerbs.Any(verb => words.Count > verb.Length && words.Take(verb.Length).SequenceEqual(verb)
            && !words[verb.Length].EndsWith('s') && !words[verb.Length].EndsWith("ed", StringComparison.Ordinal));
    }

    private static HashSet<string> ReadStepWords(bool withKeys)
    {
        var words = new HashSet<string>(withKeys ? SaidWords : [], StringComparer.Ordinal);
        foreach (var line in System.Split('\n').Select(l => l.Trim()).SkipWhile(l => l != "Steps:").Skip(1).TakeWhile(l => l.Length > 0))
        {
            var keys = line.StartsWith("keys ", StringComparison.Ordinal);
            if (keys && !withKeys) continue;
            foreach (var part in (keys ? line[(line.IndexOf(" - ", StringComparison.Ordinal) + 3)..] : line.Split(" - ")[0]).Split(','))
            {
                var said = part.Trim().Split(' ');
                if (keys) said = said[1..]; // the combination, then what it does
                if (said.FirstOrDefault(w => w.Length > 2 && w.All(char.IsAsciiLetterLower)) is { } word) words.Add(word);
            }
        }
        words.Remove("none");
        return words;
    }

    /// <summary>A listed folder this close to the name said is that folder ("archives", archive), not a new one.</summary>
    private const double SameFolder = 0.75;

    /// <summary>The app the words name, the last one said ("close chrome and go back to word"): then that is the one to go back to.</summary>
    private string? LastNamed(string heard)
    {
        var said = $" {TextNorm.Simplify(heard)} ";
        return (appNames ?? new HashSet<string>()).Select(a => (App: a, At: said.LastIndexOf($" {a} ", StringComparison.Ordinal))).Where(x => x.App.Length > 0 && x.At >= 0)
            .OrderByDescending(x => x.At + x.App.Length).ThenByDescending(x => x.App.Length).Select(x => x.App).FirstOrDefault();
    }

    /// <summary>The window the words name ("go back to my note": Notepad), or else the one used before.</summary>
    private static SlmToolCall Before(string heard, ScreenSnapshot? screen) => NamedWindows(heard, screen) switch
    {
        [var one] => Step(SlmPlanner.OpenApp, ("app", one)),
        [] => BackTo(screen) with { Guess = GuessedFrom.Before },
        var several => AskWhich(several),
    };

    /// <summary>
    /// The apps of the open windows behind that a word said belongs to: the start of the app's name ("note", Notepad)
    /// or a word of its name or title ("budget", Excel - budget). Words the page uses to say "the window before" name nothing.
    /// </summary>
    private static List<string> NamedWindows(string heard, ScreenSnapshot? screen)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(heard)).Where(w => w.Length >= 4 && !StepWords.Contains(w) && !BeforeWords.Contains(w))
            .SelectMany(w => w.EndsWith('s') ? (string[])[w, w[..^1]] : [w]).ToList();
        return [.. (screen?.OpenWindows ?? []).Skip(1).Where(w =>
            {
                var app = TextNorm.Simplify(w.App);
                var parts = TextNorm.Parts($"{app} {TextNorm.Simplify(w.Title.Replace('.', ' '))}");
                return words.Any(s => app.StartsWith(s, StringComparison.Ordinal) || parts.Contains(s));
            }).Select(w => w.App).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The words of the page's own lines for going to a window.</summary>
    private static readonly HashSet<string> BeforeWords = [.. System.Split('\n').Select(l => l.Trim())
        .Where(l => l.StartsWith("open ", StringComparison.Ordinal) || l.StartsWith(LastWindow, StringComparison.Ordinal)).SelectMany(l => TextNorm.Parts(TextNorm.Simplify(l)))];

    private static bool Same(string a, string b) => TextNorm.Simplify(a) == TextNorm.Simplify(b);

    /// <summary>
    /// The window used last before this one (<see cref="OpenWindow.Recent"/>). The person is asked when that is not
    /// known and there are several, or when another one was hidden: either could be meant.
    /// </summary>
    public static SlmToolCall BackTo(ScreenSnapshot? screen)
    {
        var others = (screen?.OpenWindows ?? []).Skip(1).ToList();
        var used = others.Where(w => w.Recent is not null).OrderBy(w => w.Recent).ToList();
        var last = used.FirstOrDefault() ?? (others.Count == 1 ? others[0] : null);
        if (last is null) return AskWhich(screen);
        return used.FirstOrDefault(w => w.Minimized == true) is { } hidden && !Same(hidden.App, last.App) ? AskWhich([last.App, hidden.App]) : Step(SlmPlanner.OpenApp, ("app", last.App));
    }

    /// <summary>The question when it is not clear which window is meant.</summary>
    public static SlmToolCall AskWhich(ScreenSnapshot? screen) =>
        AskWhich([.. (screen?.OpenWindows ?? []).Skip(1).OrderBy(w => w.Recent ?? int.MaxValue).Select(w => w.App).Distinct(StringComparer.OrdinalIgnoreCase)]);

    private static SlmToolCall AskWhich(IReadOnlyList<string> apps) =>
        Step(SlmPlanner.AskUser, ("question", apps.Count == 0 ? "Which window should I open?" : $"Which window: {string.Join(", ", apps.Take(4))}?"));

    private static SlmToolCall Step(string tool, params (string Key, string Value)[] args)
    {
        var o = new JsonObject();
        foreach (var (k, v) in args) o[k] = v;
        return new SlmToolCall(tool, o, o.ToJsonString());
    }

    /// <summary>
    /// Run log, 21 Dec 2026: "can you please write me an essay on polar bears" opened Wispr Flow (a hidden
    /// dictation app) and wrote there; "write an essay on polar bears" pressed Ctrl+A first, so the essay would
    /// replace the page. In a plan that writes, an app the words do not name is not brought forward (the text
    /// goes where the cursor is), and Ctrl+A is kept only when the words ask to replace or clear.
    /// </summary>
    private static List<SlmToolCall> WritesHere(IReadOnlyList<SlmToolCall> calls, string heard)
    {
        var said = TextNorm.Parts(TextNorm.Simplify(heard)).ToHashSet(StringComparer.Ordinal);
        var kept = new List<SlmToolCall>();
        foreach (var call in calls)
        {
            if (call.Name is SlmPlanner.OpenApp or SlmPlanner.SwitchApp && !(call.Arguments?[OpenWindow.Arg]?.GetValue<string>() is { } title && WindowTitles.Names(heard, new OpenWindow("", title)))
                && TextNorm.Parts(TextNorm.Simplify(call.Arguments?["app"]?.GetValue<string>() ?? "")) is { Count: > 0 } app && !app.All(said.Contains))
            {
                SlmRepairs.Hit("short planner: writing, an app not named is not opened");
                continue;
            }
            if (Pressed(call, "ctrl+a") && !said.Overlaps(ReplaceWords))
            {
                SlmRepairs.Hit("short planner: writing, select all not asked for");
                continue;
            }
            kept.Add(call);
        }
        return kept;
    }

    private static readonly HashSet<string> ReplaceWords = new(StringComparer.Ordinal)
        { "replace", "instead", "clear", "over", "everything", "all", "whole", "erase", "delete", "rewrite" };

    private static SlmToolCall Compose(string what)
    {
        var args = new JsonObject { ["what"] = what };
        return new SlmToolCall(SlmPlanner.Compose, args, args.ToJsonString());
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
        // "no more noise" has no word for the sound that the planner knows: as the whole plan, mute is the model's reading and is kept.
        // Not where the words name a Windows setting ("turn on do not disturb").
        if (only && call.Name == SlmPlanner.SystemSet && call.Arguments?["property"]?.GetValue<string>() == "mute" && call.Arguments["value"]?.GetValue<string>() == "on" && settings.Find(heard) is null)
        {
            var kept = (JsonObject)call.Arguments.DeepClone();
            kept[SlmPlanner.RecipeArg] = 0;
            return call with { Arguments = kept };
        }
        // "mute the laptop" answered "mute off".
        if (call.Name == SlmPlanner.SystemSet && call.Arguments?["property"]?.GetValue<string>() == "mute" && call.Arguments["value"]?.GetValue<string>() == "off"
            && said.Contains("mute") && !said.Overlaps(["off", "unmute", "un", "stop", "remove", "undo"]))
        {
            SlmRepairs.Hit("short planner: mute means on");
            return new SlmToolCall(call.Name, new JsonObject { ["property"] = "mute", ["value"] = "on" }, "{\"property\":\"mute\",\"value\":\"on\"}");
        }
        // "Play the video" answered "media next" would play another one.
        if (call.Name == SlmPlanner.SystemSet && call.Arguments?["property"]?.GetValue<string>() == "media" && call.Arguments["value"]?.GetValue<string>() is "next" or "previous"
            && said.Overlaps(["play", "pause", "resume", "unpause", "stop", "continue"]) && !said.Overlaps(OtherOneWords))
        {
            SlmRepairs.Hit("short planner: nothing said of another one, so play or pause");
            return new SlmToolCall(call.Name, new JsonObject { ["property"] = "media", ["value"] = "play_pause" }, "{\"property\":\"media\",\"value\":\"play_pause\"}");
        }
        if (call.Name == SlmPlanner.Window && call.Arguments is { } args && only && SlmPlanner.Parts(heard).Count <= 1)
        {
            // 29 Dec 2026: "close Chrome" was answered "minimize Google Chrome".
            var closes = said.Overlaps(["close", "quit", "exit", "shut", "kill", "terminate"]) && !said.Overlaps(["full", "fullscreen", "mode", "view", "tab", "tabs"]);
            var action = closes ? said.Overlaps(HideWords) || said.Overlaps(FillWords) ? null : "close"
                : said.Overlaps(HideWords) ? "minimize" : said.Overlaps(FillWords) || said.Contains("screen") && said.Overlaps(["full", "whole", "entire"]) ? "maximize"
                : said.Overlaps(["unminimize", "unminimise"]) ? "open" : null;
            if (action is not null && args["action"]?.GetValue<string>() != action && (closes || !said.Overlaps(["close", "quit", "exit"])))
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
    private static readonly string[] OtherOneWords = ["next", "previous", "skip", "last", "another", "other", "else", "different", "change", "before", "after", "following", "forward", "back", "again"];

    public IReadOnlyList<SlmToolCall> Read(string answer)
    {
        var calls = new List<SlmToolCall>();
        string? last = null;
        foreach (var raw in answer.Replace("</think>", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim().Trim('`').Trim();
            if (line.EndsWith("**", StringComparison.Ordinal)) line = line.TrimEnd('*').Trim(); // "last_app**" (30 Dec 2026)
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

    /// <summary>
    /// A line of the page itself, written off: "settings PAGE - network", for "my laptop is so slow today" (29 Dec 2026). A model that does so no longer thinks about
    /// what was said: the lines around it turned the dark mode off.
    /// </summary>
    public static bool CopiesThePage(string answer) => answer.Split('\n').Any(line => line.Trim().Split(' ') is [_, "PAGE" or "NAME" or "WORDS" or "ADDRESS" or "KEYS", ..]);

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
        // 23 Dec 2026 (bench, Qwen3-4B int8): a stray sign where the answer should end ("keys ctrl+v\u0752", "media next" and a
        // note) in up to 8 of 64 answers. What these steps take is plain letters and digits, so nothing of theirs is lost.
        if (PlainSteps.Contains(verb)) rest = rest.TrimEnd(Stray(rest)).Trim();
        var name = Name(rest);
        if (CopiesThePage(line)) return [];
        // "setting volume 50", "set mute on": the word before the step word.
        if (verb is "setting" or "set" && name.Split(' ')[0].ToLowerInvariant() is "volume" or "brightness" or "mute" or "media") return Line(rest);
        switch (verb)
        {
            case LastWindow:
            case "open" when Bare(name).Replace(' ', '_') == LastWindow:
                return [Call(LastWindow)];
            // 29 Dec 2026: words that are no step on the page, for things that are ("refresh Gmail", answered to "refresh my inbox",
            // was thrown away whole).
            case "refresh" or "reload":
                return [KeysCall("f5")];
            case "undo" or "redo" or "save" or "print" or "paste" or "cut":
                return [KeysCall(verb switch { "undo" => "ctrl+z", "redo" => "ctrl+y", "save" => "ctrl+s", "print" => "ctrl+p", "paste" => "ctrl+v", _ => "ctrl+x" })];
            case "back" or "go" when verb == "back" || Bare(name) is "back" or "to the previous page" or "to previous page" or "to the page before":
                return [KeysCall("alt+left")];
            case "forward" or "go" when verb == "forward" || Bare(name) is "forward":
                return [KeysCall("alt+right")];
            case "zoom" when Bare(rest) is "in" or "out":
                return [KeysCall(Bare(rest) == "in" ? "ctrl+plus" : "ctrl+minus")];
            case "play" or "pause" or "resume" or "stop" when IsThis(name) || TextNorm.Parts(TextNorm.Simplify(name)).All(w => w is "the" or "this" or "that" or "video" or "music" or "song" or "movie"):
                return [Call(SlmPlanner.SystemSet, ("property", "media"), ("value", "play_pause"))];
            case "select" when Bare(name) is "all" or "everything":
                return [KeysCall("ctrl+a")];
            case "select" or "choose" or "check" or "tick" or "focus" or "tap" when name.Length > 0 && !IsThis(name):
                return [Call(SlmPlanner.Click, ("name", name))];
            case "enter" or "input" or "dictate" when rest.Length > 0:
                return PointsOnly(rest) ? [Call(SlmPlanner.AskUser, ("question", "What should I write?"))] : [Call(SlmPlanner.TypeText, ("text", Unquoted(rest)))];
            case "go" when name.StartsWith("to ", StringComparison.OrdinalIgnoreCase) && name.Length > 5:
                return Line("open " + name[3..]);
            case "open" or "go" or "launch" or "start" when name.Length > 0:
                // "open bluetooth settings" is the page; a folder or an app is what its name says.
                if (name.Contains("settings", StringComparison.OrdinalIgnoreCase) || name.Contains(' ') && settings.Find(name) is { } page && page.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return [Page(name)];
                return Folder(name) is { } folder ? [Call(SlmPlanner.Open, ("target", folder))] : [Call(SlmPlanner.OpenApp, ("app", name))];
            case "minimize" or "maximize" or "restore" or "close":
                return IsThis(name) ? [Call(SlmPlanner.Window, ("action", verb))] : [Call(SlmPlanner.Window, ("action", verb), ("app", name))];
            case "click" or "press" or "toggle" when name.Length > 0 && !(verb == "press" && SlmPlanner.Keys(rest) is not null):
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
                    "bigger" or "larger" => [Call(SlmPlanner.Format, ("style", "bigger"))],
                    "smaller" => [Call(SlmPlanner.Format, ("style", "smaller"))],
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
                return [Call(SlmPlanner.SystemSet, ("property", "media"), ("value", MediaWords.Contains(Bare(name)) || Bare(name) == "play pause" ? "play_pause" : Bare(name)))];
            case "read" when Bare(rest) is "volume" or "brightness" or "battery" or "time" or "date": // the page has only the first two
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
            // Websites (23 Dec 2026): the planner's go_to_website and search_page, which had no step word here ("go to
            // youtube" was none, "open the bbc website" an app called "bbc website"; planner-web.yaml, 0 of 13).
            case "site" or "website" or "visit" when name.Length > 0:
                return [Call(SlmPlanner.GoToWebsite, ("address", name))];
            case "search" when Query(rest) is { Length: > 0 } query:
                return [Call(SlmPlanner.SearchPage, ("query", query))];
            case "ask":
                return [Call(SlmPlanner.AskUser, ("question", rest.Length > 0 ? rest : "What should I do?"))];
            case "reply" or "answer" when ChatOn && rest.Length > 0:
                return [Call(SlmPlanner.Reply, ("question", Unquoted(rest)))];
            case "compose" when ChatOn && rest.Length > 0:
                return [Call(SlmPlanner.Compose, ("what", Unquoted(rest)))];
            case "rewrite" when ChatOn && rest.Length > 0:
                return [Call(SlmPlanner.Rewrite, ("how", Unquoted(rest)))];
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

    /// <summary>The steps that take a key, a style, a number or on/off: never the person's own words, which may be in any script.</summary>
    private static readonly HashSet<string> PlainSteps = new(StringComparer.Ordinal) { "keys", "style", "media", "volume", "brightness", "mute", "scroll", "read" };

    private static char[] Stray(string text) => [.. text.Where(c => !char.IsAscii(c)).Distinct()];

    /// <summary>"for running shoes": the words to look for, without the "for" the model sometimes keeps.</summary>
    private static string Query(string text) => Unquoted(text.StartsWith("for ", StringComparison.OrdinalIgnoreCase) ? text[4..] : text);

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
        public bool Chat { get; set; }
    }

    public static IReadOnlyList<ShortExample> ParseExamples(string yaml) =>
        [.. (new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build().Deserialize<List<Row>>(yaml) ?? [])
            .Where(r => r.Say.Trim().Length > 0 && r.Steps.Trim().Length > 0)
            .Select(r => new ShortExample(r.Say.Trim(), r.Steps.Trim(), r.Core) { Chat = r.Chat })];

    /// <summary>data/short-examples.yaml next to understand.yaml; none when there is no file.</summary>
    public static IReadOnlyList<ShortExample> LoadExamples(string directory)
    {
        var path = Path.Combine(directory, "short-examples.yaml");
        return File.Exists(path) ? ParseExamples(File.ReadAllText(path)) : [];
    }
}
