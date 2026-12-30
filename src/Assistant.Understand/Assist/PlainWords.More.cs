using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Text;
using NumberWords = Assistant.Understand.Dictation.Formatting.NumberWords;

namespace Assistant.Understand.Assist;

/// <summary>
/// 29 Dec 2026: of 220 everyday requests written after all that is read in the other two files, a third still waited for the
/// model. The plain ones among them: "go to word", "duplicate this tab", "add this to the cart", "delete the last sentence",
/// "change the font size to fourteen", "go to line forty".
/// </summary>
public sealed partial class PlainWords
{
    private WebPlan? More(Spoken words, ScreenSnapshot screen, bool held)
    {
        var text = words.Text;
        return Tabs(text, screen) ?? TabsOfApps(text, screen) ?? Watching(text, screen) ?? Onwards(text, screen) ?? Captured(text) ?? Dismissed(text, screen) ?? SideParts(text, screen) ?? ReadAloud(text, screen) ?? Networks(text, screen) ?? PagesOfSettings(text, screen) ?? Timers(text)
            ?? NewMailTo(text, screen) ?? NewOne(text, screen) ?? Dated(text, screen) ?? Taking(text, screen) ?? Answering(words, screen) ?? Message(words, screen, held) ?? Writing(words, screen) ?? Documents(words, screen) ?? Views(text, screen) ?? Reckoning(text, screen) ?? Coding(words, screen);
    }

    // ---- a browser ----------------------------------------------------------------------------------------------------------

    private const string ThisPage = "(?:(?:this|it|the|the current)(?: (?:web ?page|page|web ?site|site|tab|article))?)";
    private static readonly Regex Duplicate = R("^(?:duplicate|clone) (?:this|the|the current)(?: browser)? (?:tab|page)$|^open (?:this|the same) (?:page|tab) (?:again )?in (?:a|another) (?:new )?tab$");
    private static readonly Regex Keep = R($"^(?:bookmark|favou?rite) {ThisPage}$|^(?:add|save|put) {ThisPage} (?:to|in|into|as) (?:(?:the|my|a) )?(?:bookmarks?|favou?rites?)$");
    private static readonly Regex AsPdf = R("^(?:save|download|export|print|convert|turn)(?: (?:this|it|that|the|my)(?: (?:web ?page|page|site|website|tab|article|document|file|note|sheet|report))?)? (?:as|to|into|in) (?:an? )?pdf(?: file| document)?$");
    private static readonly Regex PagesBack = R("^(?:(?:go|move|take me|jump) )?(?<n>one|two|three|four|five|a|\\d) (?:web )?(?:pages?|steps?|sites?) (?<way>back|backwards?|forward|forwards|ahead)$");
    private static readonly Regex ZoomTo = R("^(?:(?:set|change|put|make|turn|bring) (?:the |this )?(?:zoom|page|text)(?: level| size)?(?: to| at)?|zoom(?: in| out)?(?: (?:the|this) page)?(?: to| at)) (?<n>.+?) ?(?:percent|per ?cent|%)$");
    /// <summary>The steps of Chrome, Edge and Firefox between 100 and 500 percent, and below.</summary>
    private static readonly int[] ZoomsIn = [110, 125, 150, 175, 200, 250, 300, 400, 500], ZoomsOut = [90, 80, 75, 67, 50, 33, 25];

    private static readonly Regex SeveralTabs = R("^(?:open|give me|make|create|add|start)(?: up)?(?: me)? (?<n>two|three|four|five|six|\\d) (?:(?:new|more|empty|blank|other) )*tabs$");
    private static readonly Regex AllTabs = R("^(?:show|show me|see|view|list|search|search through|find|look through)(?: all)?(?: of)?(?: my| the| these)?(?: open)? tabs$");
    private static readonly Regex BookmarksBar = R("^(?:show|hide|toggle|open|close|remove|turn (?:on|off)|bring back|get rid of) (?:the |my )?(?:bookmarks?|favou?rites) (?:bar|tool ?bar)$");
    private static readonly Regex StopsLoading = R($"^(?:stop|cancel) (?:(?:loading|the loading)(?: {ThisPage})?|(?:the|this) page(?: from)?(?: loading)?)$");
    private static readonly Regex KeepsPage = R("^(?:download|save) (?:this|the|that) (?:whole |entire |full )?(?:web ?page|page|web ?site|site)$");
    private static readonly Regex SettingsOf = R("^(?:open up|open|go to|show me|show|bring up|take me to) (?:the |my )?(?<b>google chrome|chrome|microsoft edge|edge|browser|brave)(?:'s)? settings(?: page)?$");
    private static readonly Regex DevTools = R("^(?:open|open up|show|show me|launch|start|bring up)(?: the)? (?:developer tools?|dev tools|devtools|inspector|(?:developer |browser )?console)$|^inspect (?:this |the )?(?:web ?page|page|element|site)$");
    private static readonly Regex PageSource = R("^(?:open|show|view|see|show me)(?: the| this)? (?:(?:page|web ?page|html|website)(?:'s)? (?:source|code)(?: code)?|source(?: code)?(?: of (?:this|the) (?:page|web ?page|site|website))?|html)$");
    private static readonly Regex ClearsHistory = R("^(?:clear|delete|erase|wipe|remove) (?:(?:all|the|my|all my|all the|all of my) )?(?:(?:browser |browsing |search |web |chrome )?history|browsing data|cookies|cache|(?:cookies|cache) and (?:cookies|cache))$");

    private static WebPlan? Tabs(string text, ScreenSnapshot screen)
    {
        if (!NewTab.InBrowser(screen)) return null;
        if (SeveralTabs.Match(text) is { Success: true } several && Amount(several.Groups["n"].Value) is >= 2 and <= 9 and var many) return new WebPlan([Press("ctrl+t", many)], $"open {many} new tabs") { Here = true };
        if (AllTabs.IsMatch(text) && !NewTab.Process(screen).Equals("firefox", StringComparison.OrdinalIgnoreCase)) return Do("show the open tabs", "ctrl+shift+a");
        if (BookmarksBar.IsMatch(text)) return Do("show or hide the bookmarks bar", "ctrl+shift+b");
        if (StopsLoading.IsMatch(text)) return Do("stop loading", "escape");
        if (KeepsPage.IsMatch(text)) return Do("save this page", "ctrl+s");
        if (SettingsOf.Match(text) is { Success: true } settings && (settings.Groups["b"].Value.Length == 0 || NewTab.InBrowser(screen, settings.Groups["b"].Value) || settings.Groups["b"].Value.Equals("browser", StringComparison.OrdinalIgnoreCase)) && !NewTab.Process(screen).Equals("firefox", StringComparison.OrdinalIgnoreCase))
            return new WebPlan([Press("ctrl+t"), Text(NewTab.Process(screen).Equals("msedge", StringComparison.OrdinalIgnoreCase) ? "edge://settings" : "chrome://settings"), Press("enter")], "open the browser's settings") { Here = true };
        if (DevTools.IsMatch(text)) return Do("open the developer tools", "ctrl+shift+i");
        if (PageSource.IsMatch(text)) return Do("show the source of this page", "ctrl+u");
        if (ClearsHistory.IsMatch(text)) return Do("open the window where the history is cleared", "ctrl+shift+delete");
        if (Duplicate.IsMatch(text)) return Do("duplicate this tab", "ctrl+l", "alt+enter");
        if (Keep.IsMatch(text)) return Exact("bookmark this tab", screen) is { } star ? Opens(star) with { Says = "bookmark this page" } : Do("bookmark this page", "ctrl+d");
        if (AsPdf.IsMatch(text)) return Do("open the print window, where a PDF can be saved", "ctrl+p");
        if (PagesBack.Match(text) is { Success: true } pages && Amount(pages.Groups["n"].Value) is >= 1 and <= 9 and var n)
        {
            var back = pages.Groups["way"].Value.StartsWith("back", StringComparison.OrdinalIgnoreCase);
            return new WebPlan([Press(back ? "alt+left" : "alt+right", n)], $"go {(n == 1 ? "one page" : $"{n} pages")} {(back ? "back" : "forward")}") { Here = true };
        }
        if (ZoomTo.Match(text) is { Success: true } zoom && WholeNumber(zoom.Groups["n"].Value) is >= 25 and <= 500 and var percent)
        {
            var steps = percent == 100 ? 0 : 1 + Nearest(percent > 100 ? ZoomsIn : ZoomsOut, percent);
            return new WebPlan(steps == 0 ? [Press("ctrl+0")] : [Press("ctrl+0"), Press(percent > 100 ? "ctrl+plus" : "ctrl+minus", steps)], $"zoom to {(steps == 0 ? 100 : (percent > 100 ? ZoomsIn : ZoomsOut)[steps - 1])} percent") { Here = true };
        }
        return null;
    }

    private static readonly Regex TabOrder = R("^(?:(?<new>(?:open|create|make|start|add|give me)(?: up)?(?: me)? (?:an? )?(?:(?:new|another|blank|empty|fresh) )+tab(?: here)?|(?:a |an )?(?:new|another) tab)"
        + "|(?<close>(?:close|shut|exit)(?: down)?(?: (?:this|the|my|that|the current|the open))? (?:tab|folder|editor))|(?:(?:(?:go|move|switch|change|jump|skip)(?: on| over| back)? to|open|show me|show) )?(?:the )?(?:(?<next>next|other)|(?<before>previous|prior)) (?:tab|editor)|(?<next>(?:switch|change) (?:tabs?|editors?)))$");

    /// <summary>File Explorer, Notepad, VS Code and the console have tabs too, and each its own keys for them. "New tab" said there opened the browser.</summary>
    private static WebPlan? TabsOfApps(string text, ScreenSnapshot screen)
    {
        if (OnDesktop(screen) || TabOrder.Match(text) is not { Success: true } match) return null;
        var (says, at) = match.Groups["new"].Success ? ("open a new tab", 0) : match.Groups["close"].Success ? ("close this tab", 1) : match.Groups["next"].Success ? ("go to the next tab", 2) : ("go to the tab before", 3);
        return NewTab.Process(screen).ToLowerInvariant() switch
        {
            "explorer" => Do(says, ((string[])["ctrl+t", "ctrl+w", "ctrl+tab", "ctrl+shift+tab"])[at]),
            "notepad" => Do(says, ((string[])["ctrl+n", "ctrl+w", "ctrl+tab", "ctrl+shift+tab"])[at]),
            "code" or "notepad++" => Do(says, ((string[])["ctrl+n", "ctrl+w", "ctrl+page_down", "ctrl+page_up"])[at]),
            "windowsterminal" => Do(says, ((string[])["ctrl+shift+t", "ctrl+shift+w", "ctrl+tab", "ctrl+shift+tab"])[at]),
            _ => null,
        };
    }

    private static readonly Regex KeepsOn = R("^(?:keep|carry on|continue) (?:on )?(?:going|moving|scrolling)(?: (?<way>up|down)(?:wards?)?)?$|^scroll(?: (?<way>up|down))?(?: (?:more|a (?:bit|little)|further))? (?:to|and|so i can) (?:see|find|look at|show|read|show me)(?: me)? .+$");

    /// <summary>"Keep going down", "scroll down to see more videos".</summary>
    private static WebPlan? Onwards(string text, ScreenSnapshot screen) => KeepsOn.Match(text) is { Success: true } on && !WebWords.MoreToDo.IsMatch(text)
        ? new WebPlan([new(SlmPlanner.Scroll, new JsonObject { ["direction"] = on.Groups["way"].Value.Equals("up", StringComparison.OrdinalIgnoreCase) ? "up" : "down" })], $"scroll {(on.Groups["way"].Value.Equals("up", StringComparison.OrdinalIgnoreCase) ? "up" : "down")}") { Here = true } : null;

    private static readonly Regex Capture = R("^(?:(?:take|grab|capture|get|make|do)(?: me)? (?:an? |the |another )?(?:screen ?shot|screen ?grab|screen ?capture|snip)(?: (?:of|for) (?:this|it|that|(?:the|this|my) .{2,30}))?|(?:capture|snip|screen ?shot) (?:the |this |my )?(?:screen|window|page|part of (?:the|my) screen)|(?:open |start |use )?(?:the )?snipping tool)$");

    /// <summary>What of the screen is wanted is chosen with the mouse, or with the buttons Windows shows then.</summary>
    private static WebPlan? Captured(string text) => Capture.IsMatch(text) ? new WebPlan([Press("shift+win+s")], "take a screenshot") : null;

    private static readonly Regex Dismiss = R("^(?:close|hide|dismiss|collapse|exit|leave|get rid of|cancel) (?:the|this|that|my) (?:(?<menu>(?:drop ?down |context |start |main )?menu|drop ?down|search(?: box| bar| results)?|suggestions?|list)|(?<box>pop ?up(?: window)?|dialog(?: box| window)?|message|notifications?|banner|ads?|advertisement|cookie (?:banner|message|notice)|tool ?tip|preview|overlay))$");
    private static readonly string[] CloseNames = ["close", "dismiss", "close dialog", "close ad", "close banner", "close popup", "hide", "close message", "close notification"];

    /// <summary>"Close the menu": Escape, or for a box on the page its own "Close". The model closed the window.</summary>
    private static WebPlan? Dismissed(string text, ScreenSnapshot screen)
    {
        if (Dismiss.Match(text) is not { Success: true } match) return null;
        var what = match.Groups["menu"].Success ? match.Groups["menu"].Value : match.Groups["box"].Value;
        if (match.Groups["box"].Success && NewTab.InBrowser(screen) && CloseNames.SelectMany(n => OnThePage(n, screen)).DistinctBy(c => c.Id).ToList() is [var only]) return This(only, screen) with { Says = $"close the {what}" };
        return Do($"close the {what}", "escape");
    }

    private static readonly Regex SideSaid = R("^(?:close|hide|collapse|show|open|expand|toggle|get rid of|bring back|minimi[sz]e)(?: me)? (?:the |this |my )?(?<part>(?:left |right )?side ?(?:bar|panel|pane|menu)|navigation(?: (?:bar|panel|pane|menu))?|preview pane|details pane)$");

    /// <summary>"Hide the sidebar": File Explorer has keys for its panes; on a page it is the one button that names it ("Close sidebar"). Escape does nothing to them.</summary>
    private static WebPlan? SideParts(string text, ScreenSnapshot screen)
    {
        if (SideSaid.Match(text) is not { Success: true } match) return null;
        var part = match.Groups["part"].Value.ToLowerInvariant();
        if (SlmPlanner.IsExplorer(screen.FocusedApp.Name) && !OnDesktop(screen) && part is "preview pane" or "details pane") return Do($"show or hide the {part}", part == "preview pane" ? "alt+p" : "alt+shift+p");
        var called = part.Contains("side", StringComparison.Ordinal) ? "side" : "navigation";
        return screen.Controls.Where(c => c.Enabled && c.ControlType == "Button" && NameParts(c.Name) is { Count: <= 5 } name && name.Any(w => called == "side" ? w is "sidebar" or "side" : w == called)).DistinctBy(c => c.Name).ToList() is [var only]
            ? new WebPlan([Click(only.Name)], $"click {only.Name}") { Here = true } : null;
    }

    private static readonly Regex AloudSaid = R("^(?:(?:start )?read(?:ing)?(?: (?:it|me|(?:this|the|that|my)(?: (?:page|web ?page|article|story|text|document|file|e-?mail|message|paragraph|line))?|everything|to me|for me|out loud|out|aloud|loudly))+|(?:start |use |turn on )?(?:the )?(?:read aloud|narrator|screen reader))$");

    /// <summary>The model scrolled. Only Edge has a voice that a key starts.</summary>
    private static WebPlan? ReadAloud(string text, ScreenSnapshot screen) =>
        !AloudSaid.IsMatch(text) ? null
            : NewTab.Process(screen).Equals("msedge", StringComparison.OrdinalIgnoreCase) ? Do("read this page aloud", "ctrl+shift+u")
            : new WebPlan([], "read this aloud") { Nothing = "This app cannot read aloud. Microsoft Edge can, for a page that is open in it" };

    private static int Nearest(int[] among, int to) => Enumerable.Range(0, among.Length).MinBy(i => Math.Abs(among[i] - to));

    private static int? WholeNumber(string said)
    {
        var words = Parts(said).SkipWhile(w => w is "a" or "an").ToList();
        return words.Count > 0 && NumberWords.Parse(words, 0) is { IsOrdinal: false, IsDecimal: false } n && n.End == words.Count && n.Value is >= 0 and <= 100_000 ? (int)n.Value : null;
    }

    // ---- a video on YouTube ---------------------------------------------------------------------------------------------------

    private const string Film = "(?:(?:the|this|that) (?:video|clip|movie|film|song|episode))";
    private const string Bit = "(?:(?:just )?a (?:tiny |little |small )?(?:bit|little)|slightly|(?:a few|some) (?:more )?seconds|some)";
    private static readonly Regex BitOn = R($"^(?:(?:(?<back>rewind)|fast[ -]?forward)(?: (?:it|{Film}))?(?: {Bit})?|(?:go|skip|jump|move) (?:(?<back>back(?:wards?)?)|ahead|forwards?) {Bit}(?: in {Film})?)$");
    private static readonly Regex FromStart = R($"^(?:(?:restart|replay) {Film}|(?:start|play|watch) (?:(?:it|{Film}) )?(?:over|again from the (?:start|beginning)|from the (?:very )?(?:start|beginning|top))(?: again)?|start (?:it|{Film}) (?:over|again)|(?:go|jump|skip)(?: back)? to the (?:start|beginning) of {Film})$");
    private static readonly Regex Faster = R($"^(?:speed (?:it|{Film}) up|speed up(?: (?:it|{Film}))?|(?:play|make|run) (?:it|{Film}) (?:a (?:little |bit )?(?:bit )?|much )?faster|play faster|(?:increase|raise|turn up) (?:the )?(?:(?:playback|video|play) )?speed(?: of {Film})?)$");
    private static readonly Regex Slower = R($"^(?:slow (?:it|{Film}) down|slow down(?: (?:it|{Film}))?|(?:play|make|run) (?:it|{Film}) (?:a (?:little |bit )?(?:bit )?|much )?slower|play slower|(?:decrease|reduce|lower|turn down) (?:the )?(?:(?:playback|video|play) )?speed(?: of {Film})?)$");
    private static readonly Regex TwiceAsFast = R($"^(?:(?:play|watch|set|make|change|put|run)(?: (?:it|{Film}|the (?:(?:playback|video) )?speed))? (?:at|to|in|on) )?(?:double|twice|two x|2 ?x|two times)(?: the)?(?: normal)?(?: speed)?$");

    /// <summary>The keys YouTube has for itself, where a video is shown.</summary>
    private static readonly Regex Comments = R("^(?:open|show(?: me)?|go(?: down)? to|scroll(?: down)? to|read|see|view|check)(?: out)? (?:the |all |all the |some )?comments?(?: section| below)?$");

    private static WebPlan? Watching(string text, ScreenSnapshot screen)
    {
        if (!NewTab.InBrowser(screen) || PlayerButton(screen, "pause") is null && PlayerButton(screen, "play") is null) return null;
        if (BitOn.Match(text) is { Success: true } bit) return bit.Groups["back"].Success ? ToPlayer(screen, "go back 10 seconds", "j") : ToPlayer(screen, "go ahead 10 seconds", "l");
        if (Comments.IsMatch(text)) return new WebPlan([new PlannedStep(SlmPlanner.Scroll, new JsonObject { ["direction"] = "down", ["amount"] = 15 })], "scroll down to the comments") { Here = true };
        if (FromStart.IsMatch(text)) return ToPlayer(screen, "play it from the start", "0");
        if (Faster.IsMatch(text)) return ToPlayer(screen, "play it faster", "shift+period");
        if (Slower.IsMatch(text)) return ToPlayer(screen, "play it slower", "shift+comma");
        return TwiceAsFast.IsMatch(text) ? ToPlayer(screen, "play it at double speed", "shift+period", 4) : null;
    }

    /// <summary>
    /// YouTube takes its keys wherever the page has the keyboard. While the cursor is in a box or in the address bar they would be typed
    /// there, so one of the player's buttons gets the keyboard first.
    /// </summary>
    private static WebPlan? ToPlayer(ScreenSnapshot screen, string says, string keys, int times = 1)
    {
        if (!NewTab.InBrowser(screen) || !Parts(screen.FocusedApp.WindowTitle).Contains("youtube")) return null;
        if (screen.FocusedField is null) return new WebPlan([Press(keys, times)], says) { Here = true };
        return (PlayerButton(screen, "pause") ?? PlayerButton(screen, "play")) is { } button ? new WebPlan([Cursor(button.Name), Press(keys, times)], says) { Here = true } : null;
    }

    // ---- Windows' settings, and its clock -----------------------------------------------------------------------------------------

    private const string Worn = "(?:(?:blue ?tooth )?(?:head ?phones?|ear ?phones?|ear ?buds|head ?set|air ?pods|speakers?|mouse|keyboard|controller))";
    private static readonly Regex Network = R($"^(?:(?<off>disconnect)(?: me)?(?: from)?|connect(?: me)?(?: to)?|join|pair(?: with)?) (?:the |my |an? |our )?(?:new |another |other |home |office |college |hostel |work |school )?(?:(?<wifi>wi ?-?fi|wireless|internet|network|net)(?: network)?|(?<blue>blue ?tooth)(?: device)?|(?<blue>{Worn}|device)(?: (?:to|with|over|by|on|using|through) (?:the |my )?(?:blue ?tooth|laptop|computer|pc))?)$");

    private WebPlan? Networks(string text, ScreenSnapshot screen)
    {
        if (Network.Match(text) is not { Success: true } match) return null;
        var what = match.Groups["wifi"].Success ? "wifi" : "bluetooth";
        return match.Groups["off"].Success && (what == "wifi" || match.Groups["blue"].Value.StartsWith("blue", StringComparison.OrdinalIgnoreCase)) ? Switching($"turn off {what}", screen) : PageOfSettings(what);
    }

    private WebPlan? PageOfSettings(string name) => Settings.Find(name) is { } page ? new WebPlan([new(SlmPlanner.Open, new JsonObject { ["target"] = $"{name} settings" })], $"open the {page.Name} settings") : null;

    private static readonly Regex Changing = R("^(?:change|set|adjust|customi[sz]e|modify|edit|pick|choose|update|manage|open|go to|show me|show|take me to|find) (?<whose>the |my |a new |a different |a )?(?<x>.{3,30}?)(?<page> (?:page|options?|preferences|section))?$");
    /// <summary>What nothing but the PC has. The rest ("notifications", "account") is as often that of a page or an app.</summary>
    private static readonly HashSet<string> OfThePc = new(StringComparer.Ordinal)
    {
        "wallpaper", "desktop background", "lock screen", "screen resolution", "resolution", "display resolution", "taskbar", "task bar", "time zone", "default browser", "default apps", "startup apps", "mouse speed", "pointer speed",
        "cursor size", "pointer size", "power plan", "sleep settings", "keyboard language", "desktop wallpaper", "desktop theme", "volume mixer",
    };
    private static readonly HashSet<string> OtherNames = new(StringComparer.Ordinal) { "desktop wallpaper", "power plan", "desktop theme", "display resolution" };

    private static readonly Regex GoesThere = R("^(?:open|go to|show me|show|take me to|find) ");
    private static bool InSettings(ScreenSnapshot screen) => NewTab.Process(screen).Equals("systemsettings", StringComparison.OrdinalIgnoreCase) || screen.FocusedApp.Name == "Settings";

    /// <summary>"Change my wallpaper"; and with Settings or the desktop in front any page of it: "open the sound page".</summary>
    private WebPlan? PagesOfSettings(string text, ScreenSnapshot screen)
    {
        if (Changing.Match(text) is not { Success: true } match) return null;
        var said = match.Groups["x"].Value.ToLowerInvariant();
        if (said is "windows settings" or "pc settings" or "computer settings" or "laptop settings" or "my settings") return new WebPlan([Open("settings")], "open Settings");
        if (!OfThePc.Contains(said) && !(InSettings(screen) && (match.Groups["page"].Success || GoesThere.IsMatch(text))) && !(OnDesktop(screen) && said is "background" or "theme" or "themes" or "colors" or "colours")) return null;
        if (Exact(said, screen) is not null) return null; // what is on the screen is pressed
        return PageOfSettings(OtherNames.Contains(said) ? said switch { "desktop wallpaper" => "wallpaper", "power plan" => "power", "desktop theme" => "theme", _ => "resolution" } : said);
    }

    private static readonly Regex TimerSaid = R("^(?:(?:set|start|create|make|add|put|give me|open)(?: up| on)? )?(?:an? |the |my )?(?:.{2,24}? )?(?<what>timer|alarm|stop ?watch)(?: (?:for|of|to|at|on|in|after) .{1,60})?$|^(?:wake me(?: up)?) (?:at|in|by) .{1,40}$");
    private static readonly Regex Remind = R("^(?:remind me|(?:set|add|create|make)(?: me)? (?:an? )?reminder)\\b");

    /// <summary>This app keeps no timers. The Clock does, and the time is for the user to choose there.</summary>
    private WebPlan? Timers(string text)
    {
        if (Remind.IsMatch(text)) return new WebPlan([], "set a reminder") { Nothing = "This app cannot set reminders yet" };
        if (WebWords.GoesOn(text) || TimerSaid.Match(text) is not { Success: true } match || match.Groups["what"].Value.Length == 0 && !text.StartsWith("wake", StringComparison.OrdinalIgnoreCase)) return null;
        var page = match.Groups["what"].Value.ToLowerInvariant() switch { "timer" => "Timer", "stopwatch" or "stop watch" => "Stopwatch", _ => "Alarm" };
        var clock = installed.Count == 0 ? "clock" : ((string[])["clock", "alarms clock", "alarms and clock"]).FirstOrDefault(installed.Contains);
        return clock is null ? null : new WebPlan([Open(clock), Click(page)], $"open the {page.ToLowerInvariant()} page of Clock, where the time can be set") { Final = true, LetsChoose = true };
    }

    // ---- the mail, and new documents ------------------------------------------------------------------------------------------------

    private static readonly Regex MyMail = R("^(?:check|open(?: up)?|show(?: me)?|go to|see|view|look at|bring up|switch to|take me to) (?:(?:(?:my|the) )?(?:e-?mails?|mails?|inbox|mail ?box)|(?:(?:my|the) )?(?:new|latest) (?:e-?)?mails)(?: (?:app|inbox))?$");

    /// <summary>"Check my email", in whatever it is read: the inbox on the screen, the window that is open, Outlook when it is installed, or else Gmail.</summary>
    private WebPlan? Mail(string text, ScreenSnapshot screen)
    {
        if (!MyMail.IsMatch(text)) return null;
        if (Exact("inbox", screen) is { } inbox) return Opens(inbox) with { Says = "open the inbox" };
        var open = (screen.OpenWindows ?? []).Where(w => !IsFront(w, screen) && (Parts(w.App).Any(MailApps.Contains) || Parts(w.Title).Any(MailApps.Contains))).OrderBy(w => w.Recent ?? int.MaxValue).FirstOrDefault();
        if (open is not null) return new WebPlan([To(open, screen)], "go to your email");
        if (((string[])["outlook", "outlook new", "outlook classic", "mail", "thunderbird"]).FirstOrDefault(installed.Contains) is { } app) return new WebPlan([Open(app)], "open your email");
        List<PlannedStep> steps = [Press("ctrl+t"), Text("mail.google.com"), Press("enter")];
        if (!NewTab.InBrowser(screen)) steps.Insert(0, Open(NewTab.Browser("", screen, installed)));
        return new WebPlan(steps, "go to Gmail");
    }

    private static readonly Regex MailTo = R("^(?:(?:send|write|compose|start|draft|create|make)(?: me)? (?:an?|the|another) (?:new |quick |short )?(?:e-?mail|mail) (?:to|for)|e-?mail) (?<who>[\\w.'@-]+(?: (?!about\\b|regarding\\b|on\\b|with\\b)[\\w.'-]+)?)(?: (?:about|regarding|with (?:the )?subject) (?<about>.{2,70}))?$");

    /// <summary>"Send an email to Asha", with nothing said of what is to be in it: a new one, and the name where the cursor is then. The model wrote an email in Notepad.</summary>
    private WebPlan? NewMailTo(string text, ScreenSnapshot screen)
    {
        if (MailTo.Match(text) is not { Success: true } match || match.Groups["who"].Value is not { Length: > 1 } who || Parts(who).Any(NoPerson.Contains) || Mail("check my mail", screen) is not { } mail) return null;
        var compose = MailNames.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null);
        // Outlook calls it "New mail" or "New Email", Gmail "Compose".
        IReadOnlyList<PlannedStep> first = compose is not null ? [Click(compose.Name)] : IsMail(screen) && screen.Controls.Count == 0 ? [Click(NewTab.InBrowser(screen) ? "Compose" : "New mail")] // just opened: "open gmail and write an email to Ravi"
            : [.. mail.Steps, Click(mail.Steps[^1].Text("app") is { } app && Parts(app).Contains("outlook") ? "New mail" : "Compose")];
        if (match.Groups["about"] is { Success: true, Value: var about })
        {
            if (UnfinishedWords.All(about) || WebWords.MoreToDo.IsMatch(about)) return null;
            if (screen.FocusedField is { IsPassword: false } && !NewTab.InBrowser(screen) && !IsMail(screen)) return null; // in Word it is for the model to write
            about = char.ToUpperInvariant(about[0]) + about[1..];
            return new WebPlan([.. first, Cursor("Subject"), Text(about), Cursor(NewTab.InBrowser(screen) || mail.Steps.Any(s => s.Tool == SlmPlanner.TypeText) ? "To recipients" : "To"), Text(Capitals(who))], $"start an email to {Capitals(who)} about “{SlmPlanner.Clip(about, 60)}”") { Here = compose is not null, Final = true };
        }
        return new WebPlan([.. first, Text(Capitals(who))], $"start an email to {Capitals(who)}") { Here = compose is not null, Final = true };
    }

    private static readonly string[] MailNames = ["Compose", "New mail", "New email", "New message"];
    private static readonly HashSet<string> MailApps = new(StringComparer.Ordinal) { "outlook", "gmail", "thunderbird" };

    private static readonly Regex NewIn = R("^(?:(?:(?<makes>create|make|start|begin|write)|open(?: up)?|launch|give me|get me|i (?:need|want))(?: me)? )?(?:an? |the )?(?:(?<new>new|blank|empty|fresh) )*(?:(?<app>word|excel|power ?point) (?:document|doc|file|sheet|spreadsheet|workbook|work ?sheet|presentation|slides?|slide ?show|deck)|(?<what>spreadsheet|work ?book|presentation|slide ?(?:deck|show)))(?: in (?:excel|word|power ?point))?$");

    private static readonly Regex SomeOf = R("^(?:open(?: up)?|launch|start|give me|get me|i (?:need|want))(?: me)? (?:an? |one )?(?:ms |microsoft )?(?<app>word|excel|power ?point) (?:document|doc|file|sheet|spreadsheet|workbook|work ?sheet|presentation)$");

    /// <summary>"Create a new Word document": the app, and Ctrl+N there. In the app itself Ctrl+N alone is read before this.</summary>
    private WebPlan? NewOne(string text, ScreenSnapshot screen)
    {
        // "Open a word document": which one is chosen in Word.
        if (SomeOf.Match(text) is { Success: true } some && some.Groups["app"].Value.ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal) is var which && !NewTab.Process(screen).Equals(which switch { "word" => "winword", "powerpoint" => "powerpnt", _ => which }, StringComparison.OrdinalIgnoreCase))
            return OpenWindowOf(which, screen) is { } open ? new WebPlan([To(open, screen)], $"go to {open.App}") : installed.Count > 0 && !IsApp(which, screen) ? null : new WebPlan([Open(which)], $"open {(which == "powerpoint" ? "PowerPoint" : Capitals(which))}");
        if (NewIn.Match(text) is not { Success: true } match || !match.Groups["makes"].Success && !match.Groups["new"].Success) return null;
        var app = (match.Groups["app"].Success ? match.Groups["app"].Value.ToLowerInvariant() : match.Groups["what"].Value.ToLowerInvariant() is "spreadsheet" or "workbook" or "work book" ? "excel" : "powerpoint").Replace(" ", "", StringComparison.Ordinal);
        if (installed.Count > 0 && !installed.Contains(app) && !installed.Contains($"microsoft {app}")) return null;
        var first = OpenWindowOf(app, screen) is { } window ? IsFront(window, screen) ? null : To(window, screen) : Open(app);
        return new WebPlan(first is null ? [Press("ctrl+n")] : [first, Press("ctrl+n")], $"start a new {app switch { "word" => "Word document", "excel" => "Excel workbook", _ => "PowerPoint presentation" }}") { Final = true };
    }

    /// <summary>The clock, for "insert today's date".</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.Now;

    private static readonly Regex DateWritten = R("^(?:insert|write|put|add|enter|give me)(?: in| down)? (?:today's|todays|the current|the|current) (?:(?<both>date and time|date and the time|time and date)|(?<date>date)|(?<time>time))(?: (?:here|in here|today))?$");

    private WebPlan? Dated(string text, ScreenSnapshot screen, bool inCell = false)
    {
        if (!inCell && screen.FocusedField is not { IsPassword: false } || DateWritten.Match(text) is not { Success: true } match) return null;
        var format = match.Groups["both"].Success ? "d MMMM yyyy, HH:mm" : match.Groups["date"].Success ? "d MMMM yyyy" : "HH:mm";
        var written = Clock().ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        return new WebPlan([Text(written)], $"type “{written}”") { Here = true };
    }

    // ---- buttons that are for one thing ----------------------------------------------------------------------------------------------

    private const string OneThing = "(?:it|this|that|(?:this|the|that|my) (?:e-?mail|mail|message|conversation|thread|letter|chat|post|request|invite|invitation|meeting|file|document|item|order|update|app|one))";
    private static readonly Regex ActsOnIt = R($"^(?:(?:click|tap|press|hit)(?: on)?(?: the)? )?(?:(?<x>reply to all|reply all|reply|forward|archive|delete|star|unstar|snooze|report spam|report|install|update|uninstall|accept|decline|reject|approve|edit|download)(?:(?: to)? {OneThing})(?: button)?|(?<x>reply to all|reply to everyone|reply to everybody))$");
    /// <summary>"Reply", "archive it": a button by its name, wherever there is one.</summary>
    internal static bool NamesButton(string said) => ActsOnIt.IsMatch(said) || IntoCart.IsMatch(said) || SortSaid.IsMatch(said) || SortsBy.IsMatch(said) || AnswerSaying.IsMatch(said) || SendsOn.IsMatch(said) || MarkSaid.IsMatch(said);

    private static readonly Regex IntoCart = R("^(?:(?:add|put) (?:it|this|that|(?:this|the|that) (?:item|product|one|thing)) (?:to|in|into) (?:the |my )?(?:shopping )?|add to (?:the |my )?(?:shopping )?)(?:cart|bag|basket|trolley)$");
    private static readonly string[] CartNames = ["add to cart", "add to bag", "add to basket", "add to trolley", "add to shopping cart", "add to shopping bag", "add item to cart"];
    private static readonly Regex Attaching = R("^attach (?:an? |the |some )?(?:files?|documents?|photos?|pictures?|images?)$");

    private static readonly Regex BuySaid = R("^(?:buy|order|purchase) (?:it|this|that)(?: (?:now|one|item|product))?$|^buy now$");
    private static readonly string[] BuyNames = ["buy now", "buy it now", "buy", "order now", "place order", "place your order", "purchase", "purchase now"];
    private static readonly Regex NewLetters = R("^(?:check for|get|fetch|sync|load|look for|see if there (?:is|are))(?: any| the| my| all)*(?: new| latest)* (?:e-?mails?|mails?|messages?)$");

    private static WebPlan? Taking(string text, ScreenSnapshot screen)
    {
        // The button's name is one that asks first.
        if (BuySaid.IsMatch(text)) return BuyNames.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } buys ? Opens(buys) : new WebPlan([], "buy it") { Nothing = "There is no “Buy now” button here" };
        if (NewLetters.IsMatch(text) && IsMail(screen)) return Going("refresh the inbox", screen);
        if (NewTab.InBrowser(screen) && Sorted(text, screen) is { } sorts) return sorts;
        if (IntoCart.IsMatch(text)) return CartNames.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } cart ? Opens(cart) with { Says = "add it to the cart" } : null;
        if (Attaching.IsMatch(text)) return ((string[])["attach", "attach files", "attach file", "attach a file", "add attachment"]).Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } clip ? Opens(clip) : null;
        if (MarkSaid.Match(text) is { Success: true } mark) return MarkNames(mark).SelectMany(n => OnThePage(n, screen)).FirstOrDefault() is { } marks ? This(marks, screen) : null;
        if (NextLetter.Match(text) is { Success: true } turn && OnThePage("back to inbox", screen).Count > 0) // the list has buttons of these names as well, for its pages
            return OnThePage(turn.Groups["next"].Success ? "older" : "newer", screen) is [var step] ? This(step, screen) : null;
        if (BackTo.Match(text) is { Success: true } back && Listed(back.Groups["x"].Value, screen) is { } list) return Opens(list);
        if (CloseLetter.IsMatch(text) && IsMail(screen)) return Listed("inbox", screen) is { } inbox && OnThePage("reply", screen).Count > 0 ? Opens(inbox) with { Says = "go back to the inbox" } : NewTab.InBrowser(screen) ? null : Do("close this email", "escape");
        if (ActsOnIt.Match(text) is not { Success: true } match) return null;
        var name = match.Groups["x"].Value.ToLowerInvariant() is var said && said.StartsWith("reply to ", StringComparison.Ordinal) ? "reply all" : said;
        // Whatever cannot be taken back has a name that is asked about (understand.yaml, risk_words).
        var shown = OnThePage(name, screen);
        // Gmail and Outlook have "Reply" above an email and once more below it, where the last one of a conversation ends.
        return shown.Count == 1 || shown.Count > 1 && name is "reply" or "reply all" or "forward" ? This(shown[^1], screen) : null;
    }

    private const string LowFirst = "(?:(?:low(?:est)?|small(?:est)?|cheap(?:est)?) (?:to|2) (?:high(?:est)?|big(?:gest)?|expensive)|(?:low(?:est)?|cheap(?:est)?|smallest) first|ascending)", HighFirst = "(?:(?:high(?:est)?|big(?:gest)?|expensive) (?:to|2) (?:low(?:est)?|small(?:est)?|cheap(?:est)?)|(?:high(?:est)?|biggest|most expensive|costliest) first|descending)";
    private static readonly Regex SortsBy = R($"^(?:sort|order|arrange|filter|show)(?: me)?(?: (?:it|this|these|them|everything|(?:the |all |all the )?(?:results?|products?|items?|list|page)))?(?: (?:by|on|with|in))?(?: the)? (?<x>price|cost|(?:customer )?(?:ratings?|reviews?)|popularity|newest|latest|relevance|best ?sellers?|new arrivals)(?: first| order)?(?:,? (?:from )?(?:(?<low>{LowFirst})|(?<high>{HighFirst})))?$"
        + $"|^(?:show|see|get|sort by|sort)(?: me)?(?: the)? (?:(?<low>cheapest|lowest priced?|lowest)|(?<high>most expensive|costliest|highest priced?|highest))(?: (?:one|ones|items?|products?|price))*(?: first)?$|^(?:price|sort) (?:(?<low>{LowFirst})|(?<high>{HighFirst}))$");
    private static readonly Regex SortList = R("^sort(?:ed)?(?: by\\b| products| results|$)");

    /// <summary>"Sort by price", in a shop: what the page has for it, or else its list "Sort by", and that in it.</summary>
    private static WebPlan? Sorted(string text, ScreenSnapshot screen)
    {
        if (SortsBy.Match(text) is not { Success: true } match) return null;
        var x = match.Groups["x"].Value.ToLowerInvariant();
        string[] names = match.Groups["high"].Success ? ["Price: High to Low", "Price High to Low", "Highest price", "Price: Highest first"]
            : x.Length == 0 || x is "price" or "cost" ? ["Price: Low to High", "Price Low to High", "Lowest price", "Price: Lowest first", "Price + Shipping: lowest first"]
            : x.Contains("rating", StringComparison.Ordinal) || x.Contains("review", StringComparison.Ordinal) ? ["Avg. Customer Review", "Customer Rating", "Customer Reviews", "Average rating", "Top rated", "Rating"]
            : x is "newest" or "latest" or "new arrivals" ? ["Newest Arrivals", "Newest First", "Newest", "Latest", "What's New"]
            : x is "relevance" ? ["Relevance", "Featured", "Best Match"] : ["Best Sellers", "Popularity", "Most Popular"];
        if (names.Select(n => Exact(n, screen)).FirstOrDefault(c => c is not null) is { } shown) return Opens(shown);
        // Its name says how it is sorted now: "Sort by: Featured".
        // A list to choose from is no button.
        return screen.Controls.Where(c => c.Enabled && c.ControlType is not "Edit" && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.ExpandCollapse) && SortList.IsMatch(PreparedName(c.Name))).DistinctBy(c => c.Name).ToList() is [var list]
            ? new WebPlan([Click(list.Name), Click(names[0])], $"sort by “{names[0]}”") { Here = true, Final = true } : null;
    }

    private static readonly Regex MarkSaid = R($"^mark (?:{OneThing} )?as (?<x>unread|read|important|done|complete|completed)$|^(?<star>star|flag|favou?rite) {OneThing}$|^(?<unstar>unstar|unflag|unfavou?rite) {OneThing}$");
    /// <summary>Gmail calls the star of an email that has none "Not starred".</summary>
    private static string[] MarkNames(Match mark) => mark.Groups["star"].Success ? ["star", "not starred", "flag", "favorite", "favourite"] : mark.Groups["unstar"].Success ? ["unstar", "starred", "unflag", "unfavorite"]
        : [$"mark as {mark.Groups["x"].Value.ToLowerInvariant()}", $"mark {mark.Groups["x"].Value.ToLowerInvariant()}"];

    private static readonly Regex CloseLetter = R("^(?:close|shut|exit|leave) (?:this|the|that) (?:e-?mail|mail|message|conversation|thread|letter)$");
    private static readonly Regex NextLetter = R($"^(?:(?:go to|open|show(?: me)?|read) )?(?:the |my )?(?:(?<next>next|older)|(?<previous>previous|newer)) (?:e-?mail|mail|message|conversation)$");
    private const string MailFolders = "(?:sent(?: e?-?mails?| items| messages| box)?|outbox|spam(?: e?-?mails?)?|junk(?: e?-?mails?)?|starred(?: e?-?mails?)?|snoozed|important|archived?|all mail|deleted(?: items| e?-?mails?)|trash|bin)";
    private static readonly Regex BackTo = R($"^(?:(?:go|take me|get|return|head) )?(?:back )?to (?:the |my )?(?<x>(?:[a-z]+ )?(?:inbox|list|results|drafts?|chats?|e-?mails?|messages|home ?page|main menu)|{MailFolders})(?: folder)?$|^(?:open|show(?: me)?|check|see|view) (?:the |my )?(?<x>inbox|drafts?|{MailFolders})(?: folder)?$");

    /// <summary>"Back to the inbox": the button of that name, else the folder, whose name also says how many are unread ("Inbox 3 unread").</summary>
    private static ControlInfo? Listed(string name, ScreenSnapshot screen)
    {
        name = Prepared(name);
        foreach (var called in SameFolder.FirstOrDefault(same => same.Contains(name)) ?? [name])
            if (OnTheList(called, screen) is { } found) return found;
        return null;
    }

    /// <summary>What Gmail and Outlook call the same folder.</summary>
    private static readonly string[][] SameFolder =
    [
        ["sent", "sent items", "sent mail", "sent mails", "sent email", "sent emails", "sent messages", "sent box"], ["drafts", "draft"], ["spam", "junk email", "junk", "junk mail", "spam mail", "spam mails", "spam emails", "junk mails", "junk emails"],
        ["trash", "deleted items", "bin", "deleted mails", "deleted emails", "deleted mail"], ["archive", "archived"], ["starred", "starred emails", "starred mails", "starred mail"],
    ];

    private static ControlInfo? OnTheList(string name, ScreenSnapshot screen)
    {
        return Exact($"back to {name}", screen) ?? Exact(name, screen)
            ?? (Pressable(screen, "").Where(c => c.ControlType is "Hyperlink" or "TreeItem" or "ListItem" or "Button" && PreparedName(c.Name) is var full && full.StartsWith(name + " ", StringComparison.Ordinal) && Parts(full)[^1] is "unread" or "items" or "item").DistinctBy(c => c.Name).ToList() is [var only] ? only : null);
    }

    /// <summary>The buttons and links of this name from the top, without the browser's own: its "Forward" is not that of an email.</summary>
    private static List<ControlInfo> OnThePage(string name, ScreenSnapshot screen)
    {
        var from = NewTab.InBrowser(screen) && screen.Controls.FirstOrDefault(c => AddressBarName.IsMatch(c.Name.Trim())) is { Rect: [_, var top, _, var height] } ? top + height : int.MinValue;
        return [.. Pressable(screen, "").Where(c => (c.ControlType.EndsWith("Button", StringComparison.Ordinal) || c.ControlType is "Hyperlink" or "MenuItem") && Top(c) >= from && PreparedName(c.Name) == name).OrderBy(Top)];
    }

    /// <summary>That very control, when others have its name.</summary>
    private static WebPlan This(ControlInfo control, ScreenSnapshot screen) =>
        screen.Controls.Count(c => PreparedName(c.Name) == Prepared(control.Name)) == 1 ? Opens(control) : new WebPlan([new PlannedStep(SlmPlanner.ClickMark, new JsonObject
        {
            ["number"] = 1, ["label"] = control.Name, ["mark_id"] = control.Id, ["mark_snapshot"] = screen.SnapshotId, ["mark_name"] = control.Name, ["mark_type"] = control.ControlType,
            ["mark_rect"] = new JsonArray([.. control.Rect.Select(v => (JsonNode?)v)]),
        })], $"open “{SlmPlanner.Clip(control.Name, 60)}”") { Here = true };

    private const string Verbs = "(?:(?:reply|respond|answer|write back)(?: back)?|(?:write|send|type)(?: back)? an? (?:reply|answer|response))", Letter = "(?:last |latest |new |newest )?(?:e-?mail|mail|message|one)", WhoShort = @"(?:the )?(?<who>[\w.-]+(?: [\w.-]+)?)";
    private static readonly Regex AnswerSaying = R($"^{Verbs}(?<all> (?:to )?(?:all|everyone|everybody))?(?: (?:to )?(?:it|this|that|him|her|them|(?:this|the|that) {Letter}))? (?:(?:saying|that says|to say|and say)(?: that)?|that|with(?! (?:an?|the|some|my|this|that) )) (?<x>.{{2,}})$|^{Verbs}$");
    /// <summary>"Forward this to Ravi": which Ravi is for the user to choose, from what comes up under the name.</summary>
    private static readonly Regex SendsOn = R($"^(?:forward|send on) {OneThing} to (?<who>[\\w.'@-]+(?: [\\w.'-]+)?)$");
    private static readonly Regex DoesWith = R($"^(?:(?<do>delete|archive|snooze|star|forward) (?:the |that |my |this )?{Letter} from {WhoShort}|mark (?:the |that |my |this )?{Letter} from {WhoShort} as (?<mark>read|unread|important))$");
    private static readonly Regex AnswerTo = R($"^{Verbs} (?:to )?(?:the {Letter} from {WhoShort}|{WhoShort}'s {Letter}|(?<=to ){WhoShort})(?: {Saying} (?<x>.{{2,}}))?$");

    /// <summary>
    /// "Reply saying thank you", "reply to Asha", "answer the email from Asha": the newest email from there is opened first. In
    /// front of an email it is the button "Reply", and what is said goes into the field that it opens. Sending it is an order of its own.
    /// </summary>
    private static WebPlan? Answering(Spoken words, ScreenSnapshot screen)
    {
        if (words.Text.Length == 0 || IsChats(screen)) return null;
        if (SendsOn.Match(words.Text) is { Success: true } on)
        {
            var to1 = on.Groups["who"].Value;
            return Parts(to1).Any(NoPerson.Contains) || OnThePage("forward", screen) is not { Count: > 0 } sends ? null
                : new WebPlan([.. This(sends[^1], screen).Steps, Text(to1.Contains('@') ? to1 : Capitals(to1))], $"forward it to {(to1.Contains('@') ? to1 : Capitals(to1))}") { Here = true, Final = true };
        }
        if (AnswerSaying.Match(words.Text) is { Success: true } says && !WebWords.MoreToDo.IsMatch(says.Groups["x"].Value))
            return OnThePage(says.Groups["all"].Success ? "reply all" : "reply", screen) is { Count: > 0 } shown ? With(This(shown[^1], screen).Steps, says.Groups["x"], "reply") : NoneHere(says.Groups["all"].Success ? "Reply all" : "Reply");
        // What there is a button for was read before this.
        if (ActsOnIt.Match(words.Text) is { Success: true } acts && acts.Groups["x"].Value.ToLowerInvariant() is var button && button.StartsWith("reply", StringComparison.Ordinal)) return NoneHere(button == "reply" ? "Reply" : "Reply all");
        if (DoesWith.Match(words.Text) is { Success: true } does1 && IsMail(screen) && !Parts(does1.Groups["who"].Value).Any(NoPerson.Contains))
        {
            var from = Capitals(does1.Groups["who"].Value);
            return Of("email", Parts(Prepared(does1.Groups["who"].Value)), screen) is { } theirRow && IsRow(theirRow)
                ? new WebPlan([Click(theirRow.Name), new PlannedStep(SlmPlanner.AsSaid, new JsonObject { [SlmEscalation.WordsArg] = does1.Groups["mark"].Success ? $"mark it as {does1.Groups["mark"].Value.ToLowerInvariant()}" : does1.Groups["do"].Value.Equals("delete", StringComparison.OrdinalIgnoreCase) ? "click delete" : $"{does1.Groups["do"].Value.ToLowerInvariant()} it" })],
                    $"open the email from {from}, then {(does1.Groups["mark"].Success ? $"mark it as {does1.Groups["mark"].Value.ToLowerInvariant()}" : $"{does1.Groups["do"].Value.ToLowerInvariant()} it")}") { Here = true, Final = true }
                : null;
        }
        if (AnswerTo.Match(words.Text) is not { Success: true } to || Parts(to.Groups["who"].Value).Any(NoPerson.Contains)) return null;
        var who = Parts(Prepared(to.Groups["who"].Value));
        var opened = OnThePage("reply", screen);
        var does = $"reply to {Capitals(to.Groups["who"].Value)}";
        if (Of("email", who, screen) is { } row && IsRow(row))
            return With([Click(row.Name), new PlannedStep(SlmPlanner.AsSaid, new JsonObject { [SlmEscalation.WordsArg] = "reply to it" })], to.Groups["x"], does);
        if (opened.Count > 0 && IsMail(screen))
        {
            // Whose the open email is may stand there as mere text, which is not among the controls: asked, then.
            var theirs = screen.Controls.Any(c => c.ControlType is not ("Window" or "TabItem") && About(who, PreparedParts.Of(c.Name)));
            return With(This(opened[^1], screen).Steps, to.Groups["x"], theirs ? does : $"reply to the email that is open (I cannot see that it is from {Capitals(to.Groups["who"].Value)})") is { } open ? open with { Sure = theirs } : null;
        }
        return IsMail(screen) ? new WebPlan([], does) { Nothing = $"I see no email from {Capitals(to.Groups["who"].Value)} here" } : null;

        WebPlan? NoneHere(string missing) => IsMail(screen) ? new WebPlan([], "reply") { Nothing = $"There is no “{missing}” button here{(missing == "Reply" ? ". Open the email first" : "")}" } : null;

        WebPlan? With(IReadOnlyList<PlannedStep> steps, Group x, string does)
        {
            if (!x.Success) return new WebPlan(steps, does) { Here = true, Final = true };
            if (MadeUp.IsMatch(x.Value) || UnfinishedWords.All(x.Value)) return null;
            var text = AsSentence(words.AsWritten(x.Value));
            return new WebPlan([.. steps, Text(text)], $"{does}: “{SlmPlanner.Clip(text, 60)}”") { Here = true, Final = true };
        }
    }

    internal static bool IsMail(ScreenSnapshot screen) =>
        MailApps.Contains(NewTab.Process(screen).ToLowerInvariant()) || NewTab.Process(screen).ToLowerInvariant() is "olk" || NewTab.InBrowser(screen) && Parts(screen.FocusedApp.WindowTitle).Any(MailApps.Contains);

    private static readonly Regex AnswerHere = R("^(?:(?:reply|respond|write back|answer) to|answer) (?=[\\w.'-])");
    private const string Who = @"(?<who>[\w.'-]+(?: [\w.'-]+)?)";
    private const string Saying = "(?:that says|that|saying|and say|to say)";
    /// <summary>A second name only where it cannot be the first word of the message: "tell Asha Rao that I will be late".</summary>
    private static readonly Regex MessageTo = R($"^(?:tell|message(?: to)?|text(?: to)?|write to|ping|whats ?app(?: to)?) {Who} {Saying} (?<x>.{{2,}})$"
        + @"|^(?:tell|message(?: to)?|text(?: to)?|write to|ping|whats ?app(?: to)?) (?<who>[\w.'-]+)(?: (?<x>.{2,}))?$"
        + $"|^(?:send|write)(?: an?)? (?:message|text|whats ?app|chat|note) to {Who}(?: {Saying} (?<x>.{{2,}}))?$"
        + $"|^send {Who} an? (?:message|text|whats ?app)(?: {Saying} (?<x>.{{2,}}))?$");
    private static readonly HashSet<string> SaysAll = new(StringComparer.OrdinalIgnoreCase)
        { "hi", "hello", "hey", "yes", "yeah", "yep", "no", "nope", "ok", "okay", "sure", "thanks", "sorry", "bye", "goodbye", "congratulations", "congrats", "done", "coming", "welcome", "please", "wait", "great", "good", "cool", "namaste" };
    /// <summary>"Send good morning to Asha", but not "send this page to Asha".</summary>
    private static readonly Regex SendTo = R("^send (?!(?:this|that|it|these|those|the|my|our|an?|some|another|all) ?\\b)(?<x>.{1,120}) to (?<who>[\\w.'-]+)$");
    private static readonly Regex OnWhatsApp = R("^(?:open|open up|go to|launch|start|switch to|use) whats ?app (?:and then|and|then) | (?:on|in|over|via|through|using|with) whats ?app(?= |$)|(?<=^(?:send|write) an? )whats ?app (?=message|text)");
    /// <summary>"My mom" is "Mom" in the list.</summary>
    private static readonly Regex MyOwn = R("\\bmy (?=(?:mom|mum|mummy|mother|dad|daddy|papa|father|wife|husband|brother|sister|son|daughter|boss|manager)\\b)");
    private static readonly HashSet<string> NoPerson = new(StringComparer.Ordinal) { "is", "are", "was", "were", "be", "been", "has", "have", "had", "not", "should", "does", "looks", "and", "or", "of", "for", "on", "at", "from", "by", "too", "very", "me", "saying", "say", "with", "call", "question", "questions", "comment", "comments", "first", "last", "latest", "us", "them", "him", "her", "it", "this", "that", "the", "a", "an", "my", "you", "your", "our", "everyone", "everybody", "someone", "somebody", "all", "about", "to", "in", "here", "what", "how", "if", "when", "why", "where", "print", "trash", "back",
        "box", "boxes", "size", "field", "area", "color", "colour", "style", "list", "bar", "window", "settings", "message", "messages", "text", "app", "page", "font", "align", "editor", "file", "input", "format", "history", "again", "more", "wrap", "wrapping",
        "google", "siri", "alexa", "cortana", "chatgpt", "gemini", "copilot", "claude", "windows", "computer", "assistant" };

    /// <summary>
    /// "Tell Asha I will be late": the chat that begins with that name, the words, and "Send", which is asked about. With WhatsApp in front,
    /// or from anywhere when it is named or the talk key is held: then WhatsApp comes first.
    /// </summary>
    private WebPlan? Message(Spoken words, ScreenSnapshot screen, bool held)
    {
        var text = MyOwn.Replace(OnWhatsApp.Replace(words.Text, ""), "").Trim();
        var (named, here) = (OnWhatsApp.IsMatch(words.Text), IsChats(screen));
        if (named && !here && NewTab.InBrowser(screen) && SharesPage.Match(text) is { Success: true } shares && !Parts(shares.Groups["who"].Value).Any(NoPerson.Contains))
        {
            var to = shares.Groups["who"].Value;
            return ToWhatsApp(screen) is not { } opens ? null : new WebPlan([Press("ctrl+l"), Press("ctrl+c"), opens, ChatWith(to), Press("ctrl+v"), Click("Send")], $"send the link of this page to {Capitals(to)}") { Final = true };
        }
        if (here && AnswerSaying.Match(text) is { Success: true } says && says.Groups["x"].Success && !says.Groups["all"].Success && ToWrite(words.AsWritten(says.Groups["x"].Value)) is { } answer)
            return new WebPlan([Text(answer), Click("Send")], $"write “{SlmPlanner.Clip(answer, 60)}”") { Here = true, Final = true };
        if (here) text = AnswerHere.Replace(text, "message ");
        if ((MessageTo.Match(text) is { Success: true } asked ? asked : named || here ? SendTo.Match(text) : Match.Empty) is not { Success: true } match) return null;
        if (!here && !named && (!held || OtherChats.Contains(NewTab.Process(screen)) || text.StartsWith("write", StringComparison.OrdinalIgnoreCase))) return null;
        var (who, x) = (match.Groups["who"].Value, match.Groups["x"].Success ? match.Groups["x"].Value.Trim() : null);
        // "Message Asha Rao" is no "Rao" for Asha, and "tell Ravi Kumar I will be late" no "Kumar I will" where the list has a Ravi Kumar.
        if (x is not null && (!x.Contains(' ') ? !SaysAll.Contains(x) : here && SlmPlanner.RowsOf(who, screen).Count > 0 && SlmPlanner.RowsOf($"{who} {x.Split(' ')[0]}", screen).Count > 0))
            (who, x) = ($"{who} {x.Split(' ')[0]}", x.Contains(' ') ? x[(x.IndexOf(' ') + 1)..] : null);
        if (Parts(who).Any(NoPerson.Contains) || MailWords.IsMatch(text) || IsApp(who, screen)) return null;
        if (x is not null)
        {
            if (UnfinishedWords.All(x) || WebWords.MoreToDo.IsMatch(x)) return null;
            x = words.AsWritten(x);
            // "Tell Asha to call me" is "Call me" when it is written.
            if (text.StartsWith("tell ", StringComparison.OrdinalIgnoreCase) && x.StartsWith("to ", StringComparison.OrdinalIgnoreCase) && x.Length > 5) x = x[3..];
            x = AsSentence(x);
        }
        List<PlannedStep> steps;
        if (here)
        {
            var chats = SlmPlanner.RowsOf(who, screen);
            if (chats.Count > 1 || chats.Count == 0 && SearchBox(screen) is null) return null; // which one
            steps = chats.Count == 1 ? [Click(chats[0].Name)] : [.. LookUp(Capitals(who), screen)!, ChatWith(who, lookedUp: true)];
        }
        else
        {
            if (ToWhatsApp(screen) is not { } opens) return null;
            steps = [opens, ChatWith(who)];
        }
        if (x is null) return new WebPlan(steps, $"open the chat with {Capitals(who)}") { Here = here, Final = true };
        return new WebPlan([.. steps, Text(x), Click("Send")], $"write “{SlmPlanner.Clip(x, 60)}” to {Capitals(who)}") { Here = here, Final = true };
    }

    private static readonly Regex SharesPage = R("^(?:send|share|forward) (?:(?:this|the|that)(?: (?:link|page|web ?page|web ?site|site|url|address|video|article|song|product|item|post|recipe|story))?(?: link)?|the link (?:of|to|for) (?:this|the|that)(?: (?:page|web ?page|web ?site|site|video|article|song|product))?) (?:to|with) (?<who>[\\w.'-]+(?: [\\w.'-]+)?)$");

    /// <summary>WhatsApp's window, or the app; null: there is none.</summary>
    private PlannedStep? ToWhatsApp(ScreenSnapshot screen)
    {
        var window = (screen.OpenWindows ?? []).FirstOrDefault(w => w.App.Contains("whatsapp", StringComparison.OrdinalIgnoreCase) || NewTab.IsBrowser(w.App) && Parts(w.Title).Contains("whatsapp"));
        return window is not null ? To(window, screen) : installed.Count > 0 && !installed.Contains("whatsapp") ? null : Open("whatsapp");
    }

    private static PlannedStep ChatWith(string who, bool lookedUp = false)
    {
        var args = new JsonObject { ["name"] = Capitals(who), [SlmPlanner.RowArg] = true };
        if (lookedUp) args[SlmEscalation.LookedUpArg] = true;
        return new(SlmPlanner.Click, args);
    }

    /// <summary>The words of a text, or null when they are none to write ("a poem", "the").</summary>
    internal static string? ToWrite(string said) => MadeUp.IsMatch(said) || !SaysAll.Contains(said.Trim()) && UnfinishedWords.All(said) || WebWords.MoreToDo.IsMatch(said) ? null : AsSentence(said.Trim());

    private static readonly Regex MailWords = R("\\be-?mail\\b|\\bfile\\b|\\bfolder\\b");
    private static readonly HashSet<string> OtherChats = new(StringComparer.OrdinalIgnoreCase) { "ms-teams", "teams", "slack", "discord", "telegram", "signal", "outlook", "olk" };

    internal static bool IsChats(ScreenSnapshot screen) =>
        NewTab.Process(screen).StartsWith("whatsapp", StringComparison.OrdinalIgnoreCase) || NewTab.InBrowser(screen) && Parts(screen.FocusedApp.WindowTitle).Contains("whatsapp");

    // ---- text ------------------------------------------------------------------------------------------------------------------------

    private static readonly Regex WriteSaid = R("^(?:(?:write|jot)(?: down| in)?|note down)(?: the following)? (?<x>.+)$"), SaySaid = R("^say (?<x>.+)$");
    /// <summary>Words of a request to make up a text, and hardly of the text itself.</summary>
    private static readonly Regex MadeUp = R("\\b(?:about|regarding|explaining|describing|inviting|thanking|on how|how to|code|function|program|script|lines?|words|sentences?|paragraphs?|essay|article|blog|report|answer|question|something|anything|everything|poem|story|letter|e-?mail|introduction|conclusion|headline|title|full stop|comma|question mark|exclamation mark|new line|next line|new paragraph|bullet)\\b|^(?:an?|the|some|me|my|to|in|on|down|for) |\\b(?:to|for) (?:my|the|our|an?) ");
    private static readonly Regex DeleteLast = R("^(?:delete|remove|erase|clear|take out|scratch) (?:(?<that>that|the last|the previous|my last|last|previous) )(?:(?<n>[a-z]+|\\d+) )?(?<unit>words?|letters?|characters?|sentences?|lines?|paragraphs?)$");
    private static readonly Regex SaveNamed = R("^save (?:(?:it|this|that|(?:the|this|my) (?:file|document|note|sheet|workbook|presentation)) )?(?:as|under the name|with the name|and (?:call|name) it) (?:an? (?:new )?(?:file|document|note) (?:called|named) )?(?<x>.{1,60})$");
    private static readonly Regex SaveThere = R("^save (?:it|this|that|(?:the|this|my) (?:file|document|note|sheet|workbook|presentation|picture)) (?:on|in|to|into|at) (?:(?:the|my) )?(?:desktop|documents?|downloads?|pictures?|music|videos|another (?:place|folder|location)|a different (?:place|folder|location)|usb|pen ?drive|one ?drive|.{1,30} (?:folder|drive))(?: folder)?$");
    private static readonly Regex NoFileName = R("^(?:(?:an?|the|this|that|it|new|another|different|usual|before|is|template|draft|pdf|word|text|html|image|picture|copy|file|document)(?: |$))+$|\\bpdf\\b");
    private static readonly Regex OpenFile = R("^(?:open|load|choose|pick|browse for)(?: up)? (?:a|an|another|an existing|a different|some other|an old|an older) (?:text |word |excel )?(?:file|document|doc|note|project|workbook|spreadsheet|presentation|image|picture|photo)$");
    private static readonly HashSet<string> OpensFiles = new(StringComparer.OrdinalIgnoreCase) { "notepad", "winword", "excel", "powerpnt", "mspaint", "code", "notepad++", "acrobat", "acrord32", "vlc", "devenv", "wordpad", "photoshop" };
    private static readonly Regex CloseFile = R("^(?:close|shut|exit) (?:this|the|my|that)(?: (?:current|open))? (?:file|document|doc|note|sheet|spreadsheet|workbook|presentation)$");
    private static readonly HashSet<string> KeepsTabs = new(StringComparer.OrdinalIgnoreCase) { "notepad", "code", "notepad++", "winword", "excel", "powerpnt", "acrobat" };

    private static WebPlan? Writing(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        var process = NewTab.Process(screen);
        if (SaveNamed.Match(text) is { Success: true } saved && saved.Groups["x"].Value is var called && IsText(called) && !NoFileName.IsMatch(called) && (F12Saves.Contains(process.ToLowerInvariant()) ? "f12" : ShiftSaves.Contains(process.ToLowerInvariant()) ? "ctrl+shift+s" : null) is { } keys)
        {
            var name = FileName(words.AsWritten(called));
            return new WebPlan([Press(keys), Text(name), Press("enter")], $"save this as “{SlmPlanner.Clip(name, 60)}”") { Here = true, Final = true };
        }
        if (SaveThere.IsMatch(text) && (F12Saves.Contains(process.ToLowerInvariant()) ? "f12" : ShiftSaves.Contains(process.ToLowerInvariant()) ? "ctrl+shift+s" : null) is { } elsewhere) return Do("open the Save As window, where the folder can be chosen", elsewhere);
        if (AsPdf.IsMatch(text) && F12Saves.Contains(process.ToLowerInvariant())) return Do("open the Save As window, where PDF can be chosen as the type", "f12");
        if (OpenFile.IsMatch(text) && OpensFiles.Contains(process)) return Do("open the window to choose a file", "ctrl+o");
        if (CloseFile.IsMatch(text) && KeepsTabs.Contains(process)) return Do("close this file", "ctrl+w") with { Final = true };
        if (NewTab.InTerminal(screen) || screen.FocusedField is not { IsPassword: false } field) return null;
        if (DeleteLast.Match(text) is { Success: true } deleted) return Deletes(deleted, field);
        // "Say hello", in a chat, is what is to be written there.
        if ((IsChats(screen) && SaySaid.Match(text) is { Success: true } say ? say : WriteSaid.Match(text)) is not { Success: true } write || write.Groups["x"].Value is var x && (MadeUp.IsMatch(x) || !IsText(x) || ChatPromptsDescribes(x))) return null;
        // "Write hello in it": into the note in front. "There is milk in it" is a sentence of its own.
        if (IntoIt.Replace(x, "") is { Length: > 0 } alone && alone.Length < x.Length && Parts(alone) is { Count: <= 3 } few && !few.Any(HasVerb.Contains)) x = alone;
        return new WebPlan([Text(AsSentence(words.AsWritten(x), field))], $"type “{SlmPlanner.Clip(x, 60)}”") { Here = true };
    }

    private static readonly HashSet<string> HasVerb = new(StringComparer.Ordinal) { "is", "are", "was", "were", "be", "has", "have", "had", "put", "puts", "s", "go", "goes", "comes", "come" };

    /// <summary>"Write thank you so much" is what to write, and "write a thank you" is not.</summary>
    private static readonly Regex Thanks = R("^thank you(?! (?:note|letter|e-?mail|mail|card|message|speech|post)\\b)");

    private static bool ChatPromptsDescribes(string x) => Chat.ChatPrompts.DescribesText(x) && !Thanks.IsMatch(x) || Described.IsMatch(x);

    /// <summary>"notes dot txt" is notes.txt; what a file's name cannot hold is left out.</summary>
    private static string FileName(string said) => Regex.Replace(Regex.Replace(said.Trim(), " dot (?=\\w{1,5}$)", ".", RegexOptions.IgnoreCase), "[<>:\"/\\\\|?*]", "");

    /// <summary>With a capital letter, as dictated words get it, where a sentence starts.</summary>
    private static string AsSentence(string x, FocusedField? field = null) =>
        x.Length == 0 || field?.TextBefore?.TrimEnd(' ') is { Length: > 0 } before && before[^1] is not ('.' or '!' or '?' or '\n' or '\r') || field is not null && Parts(field.Name).Contains("search") ? x : char.ToUpperInvariant(x[0]) + x[1..];

    /// <summary>
    /// "Delete the last sentence", "delete the last three words": counted in what stands before the cursor, where it can be read.
    /// The model took one word away and left the rest.
    /// </summary>
    private static WebPlan? Deletes(Match match, FocusedField field)
    {
        var unit = match.Groups["unit"].Value.ToLowerInvariant().TrimEnd('s');
        if ((match.Groups["n"].Success ? Amount(match.Groups["n"].Value) : 1) is not (>= 1 and <= 30 and var n)) return null;
        var says = $"delete {(match.Groups["that"].Value.Equals("that", StringComparison.OrdinalIgnoreCase) ? "that" : "the last")} {(n == 1 ? unit : $"{n} {unit}s")}";
        if (unit == "word") return new WebPlan([Press("ctrl+backspace", n)], says) { Here = true };
        if (unit is "letter" or "character") return new WebPlan([Press("backspace", n)], says) { Here = true };
        if (field.TextBefore is not { Length: > 0 } before) return null;
        var from = before.Length;
        for (var i = 0; i < n; i++)
        {
            if (Start(before[..from], unit) is not { } start || start == 0 && before.Length >= WholeText) return null; // it may begin further back
            from = start;
        }
        var letters = before[from..].Replace("\r\n", "\n", StringComparison.Ordinal).Length;
        if (letters == 0) return null;
        List<PlannedStep> steps = [.. Enumerable.Range(0, letters / 50).Select(_ => Press("backspace", 50)), .. letters % 50 > 0 ? new[] { Press("backspace", letters % 50) } : []];
        return new WebPlan(steps, says) { Here = true, Final = true };
    }

    /// <summary>As much as is read of it (120 letters): what starts there may have started before.</summary>
    private const int WholeText = 118;

    /// <summary>Where the last sentence, line or paragraph of a text begins.</summary>
    private static int? Start(string text, string unit)
    {
        var end = text.TrimEnd(' ', '\r', '\n', '\t').Length;
        if (end == 0) return null;
        if (unit != "sentence") return text.LastIndexOfAny(['\r', '\n'], end - 1) + 1;
        for (var i = end - 2; i > 0; i--)
        {
            if (text[i] is '\r' or '\n' || text[i] is ' ' && text[i - 1] is '.' or '!' or '?') return i + 1;
        }
        return 0;
    }

    // ---- Word and its like ----------------------------------------------------------------------------------------------------------------

    private static readonly Regex ListOf = R("^(?:(?:add|insert|make|use|start|put|turn on|create|give me|show|turn|set)(?: (?:it|this|that|these|them))?(?: (?:an?|the|some|as|in|into|to|with))* )?(?:(?<bullets>bullet(?:ed|s)?(?: ?points?| lists?)?|unordered list)|(?<numbers>numbered lists?|number(?:ed|ing)?(?: lists?)|numbering|ordered list))(?: (?:here|please))?$");
    private const string OfText = "(?:(?:the|my|this) )?(?:(?:text|font|letter|heading|title)(?:'s)? )?";
    private static readonly Regex FontSize = R($"^(?:change|set|make|turn|switch|put|increase|decrease|reduce) {OfText}size(?: of (?:this|it|the (?:text|font|heading|title)))? (?:(?:to|at|as) )?(?<v>.+?)(?: points?| pt| pts)?$|^(?:change|set|make|put) (?:the |this )?(?:font|text) (?:to|at) (?:size )(?<v>.+?)(?: points?)?$|^font size (?<v>[\\w ]+?)(?: points?)?$");
    private static readonly Regex FontName = R("^(?:change|set|switch|turn|make|put) (?:the |my |this )?(?:font|typeface)(?: style| name)? (?:to|as|in|into) (?<v>[\\w ]{3,30})$|^(?:use|switch to|change to) (?:the )?(?:font )?(?<v>[\\w ]{3,30}?)(?: font)$");
    private static readonly Regex SpellCheck = R("^(?:(?:check|run|do|start|fix|open)(?: (?:a|the|my|any))? )?(?:(?:spell(?:ing)?s?|grammar)(?: (?:and|or) (?:spelling|grammar|spelling))?(?: (?:checks?|checker|mistakes?|errors?))?)(?: (?:in|of|on|for) (?:this|the|my) (?:document|text|file|page))?$");
    private static readonly Regex GoToPage = R("^(?:go|jump|move|take me|scroll|skip)(?: back)? to page(?: number)? (?<n>[\\w ]{1,20})$|^page(?: number)? (?<n>[\\w ]{1,20})$|^(?:open|show(?: me)?) page (?:number )?(?<n>[\\w ]{1,20})$");
    private static readonly Regex EndPage = R("^(?:(?:go|move|jump|scroll|skip|take me)(?: back)?(?: down| up)? to |open |show me |show )(?:the )?(?:very )?(?:(?<last>last)|first) (?:page|slide)$");
    private static readonly Regex EndLine = R("^(?:(?:go|move|jump|scroll|skip|take me)(?: back)?(?: down| up)? to |show me )?(?:the )?(?:very )?(?:(?<last>last)|first) line(?: of (?:the|this|my) (?:file|document|text|page|note))?$");
    private static readonly Regex PageBreak = R("^(?:insert|add|put(?: in)?|make|start)(?: an?)? (?:page break|new page)(?: here)?$");
    private static readonly HashSet<string> Checks = new(StringComparer.OrdinalIgnoreCase) { "winword", "excel", "powerpnt", "outlook" };

    private static WebPlan? Documents(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        var process = NewTab.Process(screen).ToLowerInvariant();
        if (ListOf.Match(text) is { Success: true } list && (list.Groups["bullets"].Success ? Exact("bullets", screen) ?? Exact("bulleted list", screen) : Exact("numbering", screen) ?? Exact("numbered list", screen)) is { } button) return Opens(button);
        if (FontSize.Match(text) is { Success: true } size && WholeNumber(size.Groups["v"].Value) is >= 1 and <= 400 and var points) return Into("font size", points.ToString(System.Globalization.CultureInfo.InvariantCulture), enter: true, screen) is { } sized ? sized with { Says = $"set the font size to {points}" } : null;
        if (FontName.Match(text) is { Success: true } font && !NoFont.IsMatch(font.Groups["v"].Value)) return Into("font", Capitals(font.Groups["v"].Value), enter: true, screen) is { } set ? set with { Says = $"set the font to {Capitals(font.Groups["v"].Value)}" } : null;
        if (SpellCheck.IsMatch(text) && text.Contains(' ')) return Checks.Contains(process) ? Do("check the spelling", "f7") : null;
        if (screen.FocusedField is not null && Editors.Contains(process) && EndLine.Match(text) is { Success: true } line) return Do($"go to the {(line.Groups["last"].Success ? "last" : "first")} line", line.Groups["last"].Success ? "ctrl+end" : "ctrl+home");
        if (Paged.Contains(process) && EndPage.Match(text) is { Success: true } end) return Do($"go to the {(end.Groups["last"].Success ? "last" : "first")} page", end.Groups["last"].Success ? "ctrl+end" : "ctrl+home");
        if (process == "winword" && PageBreak.IsMatch(text)) return Do("insert a page break", "ctrl+enter");
        if (GoToPage.Match(text) is { Success: true } page && WholeNumber(page.Groups["n"].Value) is >= 1 and <= 9999 and var n)
        {
            var number = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return process switch
            {
                "winword" => new WebPlan([Press("ctrl+g"), Text(number), Press("enter"), Press("escape")], $"go to page {number}") { Here = true, Final = true },
                "sumatrapdf" => new WebPlan([Press("ctrl+g"), Text(number), Press("enter")], $"go to page {number}") { Here = true, Final = true },
                "acrobat" or "acrord32" => new WebPlan([Press("ctrl+shift+n"), Text(number), Press("enter")], $"go to page {number}") { Here = true, Final = true },
                _ => null,
            };
        }
        return null;
    }

    private static readonly Regex NoFont = R("^(?:an?|the|this|that|it|something|another|different|bigger|smaller|larger|bold|italics?|underlined?|default|normal|size|.*\\d.*)\\b");

    // ---- File Explorer ---------------------------------------------------------------------------------------------------------------------

    private static readonly Regex ViewSaid = R("^(?:(?:show|use|switch to|change to|open|view|set|go to|make|put|display|change)(?: (?:me|these|this|them|it|everything|(?:the |my |all )?(?:files|folders|items|view)))?(?: (?:as|in|to|into|with))?(?: (?:an?|the))? )?(?<v>details?|extra large icons?|large icons?|big icons?|medium icons?|small icons?|tiles?|list|content)(?<view> view)?$");
    private static readonly Regex SortSaid = R("^(?:sort|order|arrange)(?: (?:it|this|these|them|everything|(?:the |my |all )?(?:files|folders|list|items)))? (?:by (?:the )?)?(?<x>name|date|date modified|modified|time|size|type|kind|newest(?: first)?|latest(?: first)?|most recent(?: first)?|oldest(?: first)?|largest(?: first)?|biggest(?: first)?|smallest(?: first)?)$");

    private static WebPlan? Views(string text, ScreenSnapshot screen)
    {
        if (!SlmPlanner.IsExplorer(screen.FocusedApp.Name) || OnDesktop(screen)) return null;
        if (ViewSaid.Match(text) is { Success: true } match && (match.Groups["view"].Success || match.Groups["v"].Value.Contains("icon", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(text, " (?:as|in) ", RegexOptions.IgnoreCase)))
        {
            var view = match.Groups["v"].Value.ToLowerInvariant().TrimEnd('s');
            var key = view switch { "extra large icon" => 1, "large icon" or "big icon" => 2, "medium icon" => 3, "small icon" => 4, "list" => 5, "detail" => 6, "tile" => 7, _ => 8 };
            return Do($"show the files as {view switch { "detail" => "details", "list" => "a list", "content" => "content", _ => view + "s" }}", $"ctrl+shift+{key}");
        }
        if (SortSaid.Match(text) is not { Success: true } sort) return null;
        var column = sort.Groups["x"].Value.ToLowerInvariant() switch { "name" => "name", "size" => "size", "type" or "kind" => "type", var x when Regex.IsMatch(x, "^(?:larg|big|small)") => "size", _ => "date modified" };
        return Exact(column, screen) is { } head ? Opens(head) with { Says = $"sort by {column}" } : null;
    }

    // ---- Calculator ----------------------------------------------------------------------------------------------------------------------------

    private static readonly Regex LastDigit = R("^(?:delete|remove|erase|clear|take away|undo) (?:the |that )?(?:last |previous )?(?:digit|number|figure)$|^back ?space$");
    private static readonly Regex ClearSaid = R("^(?:clear|reset|erase|delete)(?: (?:it|this|that|all|everything|(?:the |my )?(?:calculator|screen|display|numbers?|result|sum|calculation)))?$|^start (?:over|again)$");
    private static readonly Regex RootOf = R("^(?:(?:what is|what's|whats|calculate|find|work out|take|get) )?(?:the )?square root(?: of (?<x>.+))?$");
    private static readonly Regex SquareOf = R("^(?:(?:what is|what's|whats|calculate|find|work out) )?(?:(?:the )?square of (?<x>.+)|(?<x>.+?) (?:squared|square))$");

    /// <summary>What "nine plus seven" is not: the keys Calculator has for the root and the square of a number are the letters @ and Q.</summary>
    private static WebPlan? Reckoning(string text, ScreenSnapshot screen)
    {
        if (!screen.FocusedApp.Name.Equals("Calculator", StringComparison.OrdinalIgnoreCase)) return null;
        if (LastDigit.IsMatch(text)) return Do("delete the last digit", "backspace");
        if (ClearSaid.IsMatch(text)) return Do("clear the calculator", "escape");
        var (root, square) = (RootOf.Match(text), SquareOf.Match(text));
        if (!root.Success && !square.Success) return null;
        var (sign, name) = root.Success ? ("@", "square root") : ("q", "square");
        var said = (root.Success ? root : square).Groups["x"].Value;
        if (said.Length == 0 || said is "it" or "that" or "this") return new WebPlan([Text(sign)], $"take the {name}") { Here = true };
        return Number(said) is { } x ? new WebPlan([Press("escape"), Text(x + sign)], $"work out the {name} of {x}") { Here = true, Final = true } : null;
    }

    private static string? Number(string said)
    {
        if (decimal.TryParse(said, System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out var digits)) return digits.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var words = Parts(said).SkipWhile(w => w is "a").ToList();
        return words.Count > 0 && NumberWords.Parse(words, 0) is { IsOrdinal: false } n && n.End == words.Count ? ((decimal)n.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // ---- code --------------------------------------------------------------------------------------------------------------------------------------

    private static readonly Regex GoToLine = R("^(?:(?:go|jump|move|take me|skip|scroll)(?: back)?(?: down| up)? to |show(?: me)? |open )?(?:the )?line(?: number)? (?<n>[\\w ]{1,24})$");
    private static readonly Regex FormatCode = R("^(?:format|beautify|tidy(?: up)?|clean up) (?:this|the|my)(?: whole)? (?:document|file|code|page)$");
    private static readonly Regex CommentOut = R("^(?:(?:un)?comment(?: out)?|toggle (?:the )?comment(?: on| for)?) (?:this|that|it|the|these)(?: (?:line|lines|code|part|selection|selected lines?))?(?: out)?$");
    private static readonly Regex RunCode = R("^(?:run|start|execute|debug|launch) (?:(?:this|the|my|it)(?: (?:program|code|project|file|app|script|application))?|debugging)$");
    private static readonly Regex NewTerminal = R("^(?:open|start|create|make|add|launch|give me)(?: me)? (?:a |an |another )?(?:new|another) terminal(?: (?:window|tab))?$");
    private static readonly Regex SearchAll = R("^(?:search|look|find)(?: for)? (?<x>.+?) (?:in|across|through|over) (?:all(?: of)?(?: the| my)? files|every file|(?:the|this|my) (?:whole |entire )?(?:project|code ?base|repo|repository|workspace|folder|code))$|^search (?:all (?:the |my )?files|(?:the|this|my) (?:whole |entire )?(?:project|code ?base|repo|repository|workspace)) for (?<x>.+)$");
    private static readonly Regex SomeFile = R("^(?:open|go to|switch to|show me|show|find)(?: up)?(?: the)?(?: file)? (?<x>[\\w-]+(?: [\\w-]+){0,3}(?: dot |\\.)[a-z]{1,6})$");
    private const string ShowIt = "(?:show|open|open up|go to|switch to|move to|focus|focus on|take me to|bring up|view|click(?: on)?)(?: me)?(?: the| my)?";
    private const string HideIt = "(?:hide|close|collapse|shut|get rid of|minimi[sz]e|toggle)(?: the| this| my)?";

    /// <summary>What is asked of VS Code by name. A line that begins with "&gt;" is typed: a command chosen from the palette by its title.</summary>
    private static readonly (Regex Said, string Says, string[] Keys)[] CodeKeys =
    [
        (R($"^{ShowIt} command (?:palette|menu)$"), "open the command palette", ["ctrl+shift+p"]),
        (R($"^{ShowIt} (?:integrated )?(?:terminal|console)(?: (?:panel|window))?$"), "go to the terminal", ["ctrl+shift+p", ">Terminal: Focus Terminal", "enter"]),
        (R($"^{HideIt} (?:integrated |bottom |output )?(?:terminal|console|panel)(?: (?:panel|window))?$"), "show or hide the panel with the terminal", ["ctrl+j"]),
        (R("^(?:clear|clean|empty)(?: the| this| my)? (?:terminal|console)$"), "clear the terminal", ["ctrl+shift+p", ">Terminal: Clear", "enter"]),
        (R($"^(?:{ShowIt}|{HideIt}|expand|bring back) (?:primary |left )?side ?(?:bar|panel|pane)$"), "show or hide the side bar", ["ctrl+b"]),
        (R($"^{ShowIt} (?:(?:file|project) )?(?:explorer|files|tree|file tree)$"), "show the files of the project", ["ctrl+shift+e"]),
        (R($"^{ShowIt} (?:source control|git|git changes|changes|version control)(?: (?:panel|view|tab))?$"), "show the changes", ["ctrl+shift+p", ">View: Show Source Control", "enter"]),
        (R($"^{ShowIt} extensions?(?: (?:panel|view|tab|marketplace))?$"), "show the extensions", ["ctrl+shift+x"]),
        (R($"^{ShowIt} (?:problems|errors|errors and warnings)(?: (?:panel|view|tab|list))?$"), "show the problems", ["ctrl+shift+m"]),
        (R($"^{ShowIt} (?:debug|debugger|run and debug)(?: (?:panel|view|tab))?$"), "show the debug view", ["ctrl+shift+d"]),
        (R("^(?:go to|open|show|find|jump to|take me to)(?: me)?(?: the| its)? definition(?: of (?:this|it|that))?$"), "go to the definition", ["f12"]),
        (R("^(?:find|show|go to|list)(?: me)?(?: all)?(?: the| its)? (?:references|usages|uses)(?: (?:of|to) (?:this|it|that))?$|^where is (?:this|it) used$"), "show where this is used", ["shift+f12"]),
        (R("^rename (?:this|the|that|it)(?: (?:symbol|variable|function|method|class))?$"), "rename this everywhere", ["f2"]),
        (R("^(?:quick fix|(?:show|open|apply)(?: me)?(?: the| a)? (?:quick )?fix(?:es)?|fix (?:this|it|that)(?: (?:error|problem|line))?)$"), "show the quick fixes", ["ctrl+period"]),
        (R("^(?:go to |show |jump to )?(?:the )?next (?:error|problem|warning)$"), "go to the next problem", ["f8"]),
        (R("^(?:go to |show |jump to )?(?:the )?(?:previous|last) (?:error|problem|warning)$"), "go to the previous problem", ["shift+f8"]),
        (R("^(?:stop|end|quit|finish)(?: the)? (?:debugging|debugger|debug session|program|code|run)$"), "stop debugging", ["shift+f5"]),
        (R("^restart(?: the)? (?:debugging|debugger|debug session|program|code)$"), "restart debugging", ["ctrl+shift+f5"]),
        (R("^step over(?: (?:this|it))?$"), "step over", ["f10"]),
        (R("^step into(?: (?:this|it))?$"), "step into", ["f11"]),
        (R("^step out(?: of (?:this|it))?$"), "step out", ["shift+f11"]),
        (R("^(?:(?:set|add|put|toggle|remove|delete|clear)(?: a| the| this)? )?break ?point(?: (?:here|on this line|on the line))?$"), "set or remove a breakpoint", ["f9"]),
        (R("^(?:split|divide)(?: the| this| my)? (?:editor|screen|view|window|tab)(?: (?:right|vertically|in two))?$"), "split the editor", ["ctrl+shift+p", ">View: Split Editor Right", "enter"]),
        (R("^save (?:all|everything)(?: (?:the |my |open |of (?:the|my) )*files)?$|^save all of them$"), "save all files", ["ctrl+k", "s"]),
        (R("^(?:toggle |turn on |turn off |switch on |switch off )?(?:the )?word wrap(?:ping)?(?: on| off)?$|^wrap (?:the |these )?lines$"), "switch line wrapping", ["alt+z"]),
        (R("^(?:show|open)(?: me)?(?: the| a)? (?:markdown )?preview$"), "show the preview", ["ctrl+shift+v"]),
        (R("^(?:re-?open|restore|bring back|undo close)(?: the| my| a)? (?:last |closed |last closed |previously closed )*(?:tab|editor|file)(?: (?:i |that i )?(?:just )?closed)?$"), "open the last closed file again", ["ctrl+shift+t"]),
        (R("^(?:open|show)(?: me)?(?: the| my)? recent(?: (?:files?|projects?|folders?|ones?))?$"), "show the recent files", ["ctrl+r"]),
        (R("^(?:build|compile)(?: (?:it|this|the (?:project|solution|code|program)|my (?:project|code)))?$"), "build the project", ["ctrl+shift+b"]),
        (R("^run (?:all )?(?:the |my |all the )?(?:unit )?tests$"), "run all tests", ["ctrl+shift+p", ">Test: Run All Tests", "enter"]),
        (R("^(?:close|shut)(?: all| all the| all my)? (?:other|the other|all the other|all other) (?:tabs|editors|files)$"), "close the other editors", ["ctrl+shift+p", ">View: Close Other Editors in Group", "enter"]),
        (R("^(?:close|shut) (?:all|every)(?: the| my| open)* (?:tabs?|editors?|files?)$"), "close all editors", ["ctrl+k", "ctrl+w"]),
    ];

    /// <summary>What VS Code has a name for. Before the apps: "close the terminal" is its own there, not the one of Windows.</summary>
    private static WebPlan? Coded(string text, ScreenSnapshot screen)
    {
        if (!NewTab.Process(screen).Equals("code", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var (said, says, keys) in CodeKeys)
            if (said.IsMatch(text)) return new WebPlan([.. keys.Select(k => k.StartsWith('>') ? Text(k[1..]) : Press(k))], says) { Here = true, Final = keys.Length > 1 };
        return null;
    }

    private static readonly HashSet<string> NumbersLines = new(StringComparer.OrdinalIgnoreCase) { "code", "notepad", "notepad++", "devenv" };

    private static WebPlan? Coding(Spoken words, ScreenSnapshot screen)
    {
        var text = words.Text;
        var process = NewTab.Process(screen);
        if (GoToLine.Match(text) is { Success: true } line && NumbersLines.Contains(process) && WholeNumber(line.Groups["n"].Value) is >= 1 and var n)
            return new WebPlan([Press("ctrl+g"), Text(n.ToString(System.Globalization.CultureInfo.InvariantCulture)), Press("enter")], $"go to line {n}") { Here = true, Final = true };
        if (!process.Equals("code", StringComparison.OrdinalIgnoreCase)) return null;
        if (FormatCode.IsMatch(text)) return Do("format this file", "alt+shift+f");
        if (CommentOut.IsMatch(text)) return Do(text.StartsWith("un", StringComparison.OrdinalIgnoreCase) ? "take the comment off this line" : "comment this line", "ctrl+slash");
        if (RunCode.IsMatch(text)) return Do("run this", "f5");
        if (NewTerminal.IsMatch(text)) return new WebPlan([Press("ctrl+shift+p"), Text("Terminal: Create New Terminal"), Press("enter")], "open a new terminal") { Here = true, Final = true };
        if (SearchAll.Match(text) is { Success: true } all && IsText(all.Groups["x"].Value)) return new WebPlan([Press("ctrl+shift+f"), Text(words.AsWritten(all.Groups["x"].Value))], $"search all files for “{SlmPlanner.Clip(all.Groups["x"].Value, 60)}”") { Here = true, Final = true };
        if (SomeFile.Match(text) is not { Success: true } file) return null;
        var name = FileName(words.AsWritten(file.Groups["x"].Value));
        return new WebPlan([Press("ctrl+p"), Text(name), Press("enter")], $"open {SlmPlanner.Clip(name, 60)}") { Here = true, Final = true };
    }

    private static readonly Regex ItsSearchBox = R("^(?:open|go to|go into|click|click on|click in|click into|tap|tap on|select|focus|focus on|use|put the cursor in|show(?: me)?|take me to|activate) (?:the |this )?(?:[\\w]+ )?search ?(?:box|bar|field|area)?$");

    /// <summary>"Go to the search box": the window's own, whatever it is called.</summary>
    private static WebPlan? ToSearchBox(string text, ScreenSnapshot screen) =>
        ItsSearchBox.IsMatch(text) && !text.Contains("google", StringComparison.OrdinalIgnoreCase) && SearchBox(screen) is { } box ? new WebPlan([Cursor(box.Name)], "go to the search box") { Here = true } : null;

    // ---- apps, and things on the screen by some of their words -------------------------------------------------------------------------------------------

    private static readonly Regex AppSaid = R("^(?:(?<open>open up|open|launch|start up|start|run|fire up|load up|load|use|bring up|pull up|i (?:need|want)(?: to (?:use|open|see))?|give me|get me|let me (?:use|see|have|open))|(?:go|switch|change|jump|hop|move)(?: back)?(?: over)? to|(?:take|get|bring) me(?: back)?(?: over)? to|return to|get back to|back to|(?<look>show me|show|see|view)) (?:up )?(?<the>the |my )?(?<app>.{2,40}?)(?: (?:app|application|program|window))?$");

    /// <summary>"Go to word", "start notepad", "take me to the quarterly report": to the window that is open, or else the app is opened. After the names on the screen.</summary>
    private WebPlan? AnApp(string text, ScreenSnapshot screen)
    {
        if (WebWords.MoreToDo.IsMatch(text) || AppSaid.Match(text) is not { Success: true } match) return null;
        var (name, opens) = (match.Groups["app"].Value, match.Groups["open"].Success);
        if (OpenWindowOf(name, screen) is { } window && !opens)
            return IsFront(window, screen) ? new WebPlan([], $"go to {window.App}") { Nothing = $"{window.App} is in front already", Already = true } : new WebPlan([To(window, screen)], $"go to {window.App}");
        if (!match.Groups["look"].Success && IsApp(name, screen))
        {
            var app = NewTab.IsAnyBrowser(name) ? NewTab.Browser("", screen, installed) : Name(name);
            return new WebPlan([Open(app)], $"open {Capitals(app)}");
        }
        var said = Parts(name);
        // "Switch to test mode" is a setting. "Open the report" may be a document that is open, but "the news" are no page about them, and "go to sleep" is none about sleep.
        var one = said.Count == 1;
        if (said.All(NoNames.Contains) || WindowTitles.Settings.Contains(said[^1]) || one && (!match.Groups["the"].Success || match.Groups["look"].Success)) return null;
        return (screen.OpenWindows ?? []).Where(w => !IsFront(w, screen) && !(one && NewTab.IsBrowser(w.App)) && Within(said, Parts(w.Title))).ToList() is not [var titled] ? null : new WebPlan([To(titled, screen)], $"go to {titled.App}");
    }

    /// <summary>
    /// "Show me the blue shoes" where a link says "Blue running shoes for women": the one thing on the page with all the words that were said. One word
    /// alone is too little to go by.
    /// </summary>
    private WebPlan? ByItsWords(string text, ScreenSnapshot screen)
    {
        if (WebWords.MoreToDo.IsMatch(text) || Called.Match(text) is not { Success: true } match || match.Groups["kind"].Success || IsApp(match.Groups["x"].Value, screen)) return null;
        var said = Parts(Prepared(match.Groups["x"].Value));
        return said.Count(w => !Small.Contains(w) && !NoNames.Contains(w)) > 1 && Of("", said, screen) is { } one ? Opens(one) : null;
    }
}
