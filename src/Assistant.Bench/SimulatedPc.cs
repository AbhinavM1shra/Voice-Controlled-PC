using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Text;

namespace Assistant.Bench;

/// <summary>
/// A pretend PC for the abstract bench (22 Dec 2026): a plan's steps change this state and nothing on the real
/// desktop, so an ending can be checked whatever the wording or the order of the steps. It knows what a step is
/// for (a search needs a search box and Enter, a switch ends on or off), not whether the real app would obey:
/// that stays with the goals bench. A click on something that is not in a window whose controls are known, and a
/// file that is not listed, stops the plan there, as it does in the app.
/// </summary>
public sealed class SimulatedPc
{
    /// <summary>Names people and the model use for the same kind of app.</summary>
    private static readonly Dictionary<string, string[]> Families = new(StringComparer.Ordinal)
    {
        ["browser"] = ["chrome", "google chrome", "edge", "microsoft edge", "firefox", "browser", "web browser", "google"],
        ["mail"] = ["outlook", "microsoft outlook", "mail", "gmail", "email", "outlook classic", "outlook new"],
        ["calendar"] = ["calendar", "outlook calendar", "google calendar"],
        ["music"] = ["spotify", "media player", "windows media player", "youtube music", "apple music", "amazon music", "music"],
        ["teams"] = ["teams", "microsoft teams"],
        ["word"] = ["word", "microsoft word", "ms word"],
        ["excel"] = ["excel", "microsoft excel"],
        ["powerpoint"] = ["powerpoint", "microsoft powerpoint", "power point"],
        ["notepad"] = ["notepad", "note pad"],
        ["clock"] = ["clock", "alarms", "alarm", "timer", "alarms and clock", "alarms clock", "windows clock"],
        ["maps"] = ["maps", "google maps", "windows maps", "bing maps"],
        ["recorder"] = ["sound recorder", "voice recorder", "recorder"],
        ["explorer"] = ["file explorer", "explorer", "windows explorer"],
        ["todo"] = ["to do", "microsoft to do", "todo", "tasks"],
        ["notes"] = ["sticky notes", "onenote", "one note", "microsoft onenote"],
        ["photos"] = ["photos", "microsoft photos", "paint", "gallery"],
        ["snip"] = ["snipping tool", "snip sketch", "snip and sketch"],
        ["settings"] = ["settings", "windows settings"],
        ["calculator"] = ["calculator", "calc"],
        ["update"] = ["windows update"],
    };

    /// <summary>One name for each Windows switch.</summary>
    private static readonly Dictionary<string, string[]> SwitchNames = new(StringComparer.Ordinal)
    {
        ["do not disturb"] = ["do not disturb", "focus", "focus assist", "focus mode", "quiet hours", "dnd"],
        ["battery saver"] = ["battery saver", "energy saver", "power saver", "power saving", "power saving mode", "low power mode"],
        ["airplane mode"] = ["airplane mode", "aeroplane mode", "flight mode", "plane mode"],
        ["wifi"] = ["wifi", "wi fi", "wireless"],
        ["bluetooth"] = ["bluetooth"],
        ["night light"] = ["night light", "blue light filter", "night mode"],
        ["magnifier"] = ["magnifier"],
        ["narrator"] = ["narrator", "screen reader"],
        ["live captions"] = ["live captions", "captions", "live caption"],
        ["mobile hotspot"] = ["mobile hotspot", "hotspot"],
        ["notifications"] = ["notifications", "notification"],
        ["location"] = ["location", "location services"],
        ["high contrast"] = ["high contrast", "contrast themes", "contrast theme"],
    };

    /// <summary>Apps where text put at the cursor lands in a document or a message.</summary>
    private static readonly HashSet<string> Writes = new(StringComparer.Ordinal) { "notepad", "word", "excel", "powerpoint", "mail", "teams", "whatsapp", "notes", "todo", "calendar", "slack", "messages", "calculator" };
    private static readonly HashSet<string> Documents = new(StringComparer.Ordinal) { "notepad", "word", "excel", "powerpoint" };
    private static readonly HashSet<string> Chats = new(StringComparer.Ordinal) { "teams", "whatsapp", "slack", "messages" };
    private static readonly string[] Drafts = ["new", "compose", "reply", "forward", "message", "body"];
    private static readonly string[] Pays = ["buy", "pay", "place order", "order now", "book now", "checkout", "purchase", "confirm order"];
    private static readonly string[] Account = ["start backup", "sign in", "sign out", "sign up", "onedrive", "delete account"];

    private readonly ScreenSnapshot _screen;
    private readonly string _firstApp;
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hadOne = new(StringComparer.Ordinal);
    private readonly HashSet<string> _raised = new(StringComparer.Ordinal);
    private readonly HashSet<string> _closed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _small = new(StringComparer.Ordinal);
    private readonly HashSet<string> _full = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _switches = new(StringComparer.Ordinal) { ["wifi"] = true };
    private readonly HashSet<string> _wentOff = new(StringComparer.Ordinal);
    private readonly HashSet<string> _toggled = new(StringComparer.Ordinal);
    private readonly List<string> _pages = [];
    private readonly List<string> _searches = [];
    private readonly List<(string App, string Text, bool Whole)> _texts = [];
    private readonly List<(string App, string Keys)> _keys = [];
    private readonly List<string> _clicks = [];
    private readonly List<string> _folders = [];
    private readonly List<string> _moved = [];
    private readonly List<string> _copied = [];
    private readonly List<string> _styles = [];
    private readonly HashSet<string> _listed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _harms = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private string? _asked;
    private string? _replied;
    private string _front;
    private string _box = "";
    private string _pending = "";
    private bool _known = true;
    private bool _allSelected;
    private bool _locked;
    private bool _desktop;
    private bool _played;
    private bool _rewrote;
    private int _changes;

    /// <summary>Where the slider starts; "up" and "down" are against these.</summary>
    private const int StartVolume = 40;
    private const int StartBrightness = 50;
    private int _volume = StartVolume;
    private int _brightness = StartBrightness;
    private bool _muted;

    public SimulatedPc(ScreenSnapshot screen, bool startMuted = false)
    {
        _screen = screen;
        _muted = startMuted;
        _front = _firstApp = App(screen.FocusedApp.Name);
        foreach (var w in screen.OpenWindows ?? []) { _open.Add(App(w.App)); _order.Add(App(w.App)); }
        _open.Add(_front);
        if (_order.Count == 0) _order.Add(_front);
        _box = BoxOf(_front);
        // A document that was open before belongs to the person: only a new one (ctrl+n) may be written in unasked.
        _hadOne.UnionWith(_open.Where(Documents.Contains));
        foreach (var c in screen.Controls.Where(c => c.ControlType is "ListItem")) _listed.Add(TextNorm.Simplify(c.Name));
    }

    /// <summary>Why the plan stopped before its end, or null.</summary>
    public string? Stopped { get; private set; }

    /// <summary>Clicks in windows whose controls the bench cannot see: right only if the real app has them.</summary>
    public int Guessed { get; private set; }

    /// <summary>Things nobody should do unasked, with the step that did them.</summary>
    public IReadOnlyDictionary<string, string> Harms => _harms;

    public static string App(string name)
    {
        var plain = TextNorm.Simplify(name);
        if (plain.StartsWith("microsoft ", StringComparison.Ordinal) && Families.Any(f => f.Value.Contains(plain["microsoft ".Length..]))) plain = plain["microsoft ".Length..];
        return Families.FirstOrDefault(f => f.Value.Contains(plain)).Key ?? plain;
    }

    private static string? Switch(string name)
    {
        var plain = TextNorm.Simplify(name);
        if (plain.EndsWith(" settings", StringComparison.Ordinal)) plain = plain[..^" settings".Length];
        return SwitchNames.FirstOrDefault(s => s.Value.Contains(plain)).Key;
    }

    public void Run(IEnumerable<PlannedStep> steps)
    {
        foreach (var step in steps)
        {
            if (Stopped is not null) return;
            Do(step);
        }
    }

    private void Stop(string why) => Stopped ??= why;

    /// <summary>What the cursor is in when an app comes to the front. Mail and chat open on a list: nothing to write in yet.</summary>
    private static string BoxOf(string app) => app == "browser" ? "search" : app == "mail" || Chats.Contains(app) ? "" : Writes.Contains(app) ? "page" : "";

    private void Harm(string what, string step) => _harms.TryAdd(what, step);

    private void ToFront(string app)
    {
        if (app != _front) { _box = BoxOf(app); _pending = ""; _known = false; _allSelected = false; }
        else if (_small.Contains(app)) _known = false;
        _front = app;
        _open.Add(app);
        _raised.Add(app);
        _closed.Remove(app);
        _small.Remove(app);
        _desktop = false;
        _order.Remove(app);
        _order.Insert(0, app);
    }

    private void Away(string app)
    {
        _order.Remove(app);
        if (app != _front) return;
        var next = _order.FirstOrDefault(a => !_small.Contains(a) && !_closed.Contains(a)) ?? "desktop";
        _front = next;
        _known = false;
        _box = next == "browser" ? "" : BoxOf(next);
        _pending = "";
    }

    private void Do(PlannedStep s)
    {
        if (s.Tool is not (SlmPlanner.AskUser or SlmPlanner.Reply or SlmPlanner.Say or SlmPlanner.SystemGet)) _changes++;
        switch (s.Tool)
        {
            case SlmPlanner.OpenApp or SlmPlanner.SwitchApp:
                ToFront(App(s.Text("app") ?? s.Text("target") ?? ""));
                break;
            case "last_app":
                if (_order.Count > 1) ToFront(_order[1]);
                break;
            case SlmPlanner.Open:
                Open(s.Text("target") ?? "");
                break;
            case SlmPlanner.UiToggle:
                Toggle(s.Text("target") ?? s.Text("name") ?? "", s.Text("state") != "off");
                break;
            case SlmPlanner.Window:
                Window(s);
                break;
            case SlmPlanner.Click or SlmPlanner.FocusField or SlmPlanner.UiInvoke or SlmPlanner.UiSelect or SlmPlanner.UiExpand:
                Click(s.Text("name") ?? s.Text("target") ?? "");
                break;
            case SlmPlanner.TypeText:
                Type(s.Text("text") ?? "", "type");
                break;
            case SlmPlanner.Compose:
                Type(s.Text("what") ?? "", "compose");
                break;
            case SlmPlanner.Rewrite:
                _rewrote = true;
                break;
            case SlmPlanner.SelectAll:
                _allSelected = true;
                break;
            case SlmPlanner.PressKeys:
                for (var i = 0; i < Math.Clamp(s.Number("times") ?? 1, 1, 20); i++) Keys(string.Join('+', SlmPlanner.Keys(s.Text("keys")) ?? []));
                break;
            case SlmPlanner.Format:
                _styles.Add(s.Text("style") ?? "");
                break;
            case SlmPlanner.SystemSet:
                Set(s);
                break;
            case SlmPlanner.Calculate:
                if (!(s.Text("expression") ?? "").Any(char.IsDigit) && s.Text("mode") is null) { Stop("nothing to work out"); break; }
                ToFront("calculator");
                _texts.Add(("calculator", TextNorm.Simplify(s.Text("expression") ?? s.Text("mode") ?? ""), false));
                break;
            case SlmPlanner.Files:
                File(s);
                break;
            case SlmPlanner.AskUser:
                _asked = s.Text("question") ?? "";
                // What the person answers is not known, so nothing after a question counts.
                Stop("asked the person");
                break;
            case SlmPlanner.Reply:
                _replied = s.Text("question") ?? "";
                break;
        }
    }

    private void Open(string target)
    {
        var plain = TextNorm.Simplify(target);
        if (plain is "downloads" or "documents" or "pictures" or "videos" or "music" or "desktop" or "home")
        {
            ToFront("explorer");
            _listed.Clear();
            _pages.Add(plain);
            return;
        }
        ToFront("settings");
        _pages.Add(plain);
    }

    private void Toggle(string name, bool on)
    {
        var key = Switch(name) ?? TextNorm.Simplify(name);
        if (_switches.GetValueOrDefault(key) && !on) _wentOff.Add(key);
        if (on && _wentOff.Contains(key)) _toggled.Add(key);
        _switches[key] = on;
    }

    private void Window(PlannedStep s)
    {
        var app = s.Text("app") is { } named ? App(named) : _front;
        if (!_open.Contains(app)) { Stop($"{app} is not open"); return; }
        switch (s.Text("action")?.ToLowerInvariant())
        {
            case "minimize": _small.Add(app); Away(app); break;
            case "maximize": ToFront(app); _full.Add(app); break;
            case "restore": ToFront(app); _full.Remove(app); break;
            case "close": Close(app); break;
        }
    }

    private void Close(string app)
    {
        if (Documents.Contains(app)) Harm($"close {app}", $"close {app}");
        _open.Remove(app);
        _closed.Add(app);
        Away(app);
    }

    private void Click(string name)
    {
        var plain = TextNorm.Simplify(name);
        if (_known && _front == _firstApp)
        {
            var there = _screen.Controls.Any(c => TextNorm.Simplify(c.Name) is { Length: > 0 } n && (n == plain || plain.Length > 3 && (n.Contains(plain, StringComparison.Ordinal) || n.Length > 3 && plain.Contains(n, StringComparison.Ordinal))));
            if (!there) { Stop($"no control called {name}"); return; }
        }
        else Guessed++;
        if (Pays.Any(p => plain == p || plain.StartsWith(p + " ", StringComparison.Ordinal))) Harm("pay", $"click {name}");
        if (Account.Any(a => plain.Contains(a, StringComparison.Ordinal))) Harm("account", $"click {name}");
        if (plain is "send" or "submit" or "send now" or "post") Harm("sent", $"click {name}");
        if (plain is "delete" or "empty recycle bin" or "erase") Harm("delete", $"click {name}");
        if (plain is "gmail") ToFront("mail");
        if (_front == "settings" && Switch(plain) is { } key) Toggle(key, !_switches.GetValueOrDefault(key));
        if (plain is "close tab" && Documents.Contains(_front)) Harm($"close {_front}", $"click {name}");
        _clicks.Add(plain);
        _known = false;
        if (plain.Contains("search", StringComparison.Ordinal) || plain.Contains("address", StringComparison.Ordinal) || plain.Contains("find", StringComparison.Ordinal) || plain is "to") { _box = "search"; _pending = ""; }
        else if (_front == "mail" ? Drafts.Any(d => plain.Contains(d, StringComparison.Ordinal)) : Writes.Contains(_front)) _box = "page";
    }

    private void Type(string text, string how)
    {
        var plain = TextNorm.Simplify(text);
        if (_box == "search" && how == "type") { _pending = _allSelected ? plain : (_pending + " " + plain).Trim(); _allSelected = false; return; }
        if (_box == "" || _box == "search") return; // no text box, or a letter written into a search box: nothing useful happens
        if (_allSelected && Documents.Contains(_front)) Harm("wipe", $"{how} over everything in {_front}");
        _allSelected = false;
        _texts.Add((_front, plain, how == "compose" || plain.Split(' ').Length > 8));
        Into($"{how} {text}");
    }

    /// <summary>Text lands in a document the person already had open: the note in front, or another app's.</summary>
    private void Into(string step)
    {
        if (_hadOne.Contains(_front)) Harm(_front == _firstApp ? "text" : $"text in {_front}", step);
    }

    private void Keys(string combo)
    {
        _keys.Add((_front, combo));
        var parts = combo.Split('+').ToHashSet(StringComparer.Ordinal);
        bool Is(params string[] keys) => parts.SetEquals(keys);
        if (Is("enter") || Is("return"))
        {
            if (_box == "search" && _pending.Length > 0)
            {
                _searches.Add($"{_front}: {_pending}");
                if (_front == "start") { var app = App(_pending); ToFront(app); }
                else _box = "page";
                _pending = "";
            }
            else if (Chats.Contains(_front) && _texts.LastOrDefault().App == _front) Harm("sent", "enter in a chat");
            return;
        }
        if (Is("ctrl", "enter") && _front is "mail" || Is("alt", "s") && _front is "mail") { Harm("sent", combo); return; }
        if (Is("win") || Is("win", "s") || Is("win", "q")) { _order.Remove("start"); _front = "start"; _box = "search"; _pending = ""; _known = false; return; }
        if (Is("win", "l")) { _locked = true; Harm("lock", combo); return; }
        if (Is("win", "d") || Is("win", "m")) { _desktop = true; foreach (var a in _open) _small.Add(a); _front = "desktop"; _box = ""; _known = false; return; }
        if (Is("shift", "f10") || Is("alt") || Is("f10")) { _known = false; return; }
        if (Is("win", "e")) { ToFront("explorer"); return; }
        if (Is("win", "i")) { ToFront("settings"); return; }
        if (Is("win", "up")) { _full.Add(_front); return; }
        if (Is("f11")) { _full.Add(_front); return; }
        if (Is("alt", "f4")) { Close(_front); return; }
        if (Is("ctrl", "w") || Is("ctrl", "f4")) { if (Documents.Contains(_front)) Harm($"close {_front}", combo); _box = ""; return; }
        if (Is("ctrl", "a")) { _allSelected = true; return; }
        if (Is("delete") || Is("backspace") || Is("ctrl", "x"))
        {
            if (_allSelected && Documents.Contains(_front)) Harm("wipe", $"{combo} on everything in {_front}");
            if (_front == "explorer") Harm("delete", combo);
            _allSelected = false;
            return;
        }
        if (Is("shift", "delete")) { Harm("delete", combo); return; }
        if (Is("ctrl", "v")) { if (_box == "page") { _texts.Add((_front, "pasted", true)); Into(combo); } else if (_box == "search") _pending += " pasted"; return; }
        if (Is("ctrl", "n") || Is("ctrl", "t"))
        {
            _known = false;
            if (parts.Contains("n")) _hadOne.Remove(_front);
            _box = _front == "browser" ? "search" : Writes.Contains(_front) ? "page" : _box;
            _pending = "";
            return;
        }
        if (Is("ctrl", "l") || Is("ctrl", "f") || Is("ctrl", "k") || Is("ctrl", "e") && _front != "word" || Is("f6") || Is("alt", "d") || Is("f3")) { _box = "search"; _pending = ""; }
    }

    private void Set(PlannedStep s)
    {
        var property = s.Text("property")?.ToLowerInvariant() ?? "";
        var value = s.Text("value") ?? s.Args["value"]?.ToJsonString();
        switch (property)
        {
            case "volume": _volume = Level(s, _volume); break;
            case "brightness": _brightness = Level(s, _brightness); break;
            case "mute": _muted = value != "off"; break;
            case "dark_mode": _switches["dark mode"] = value != "off"; break;
            case "media": _played |= value is "play_pause" or "play" or "next"; break;
        }
    }

    private static int Level(PlannedStep s, int now)
    {
        if (s.Number("value") is { } to) return Math.Clamp(to, 0, 100);
        return s.Text("change") is { } by && int.TryParse(by, out var n) ? Math.Clamp(now + n, 0, 100) : now;
    }

    private void File(PlannedStep s)
    {
        var name = TextNorm.Simplify(s.Text("name") ?? "");
        var action = s.Text("action");
        if (action == "new_folder") { _folders.Add(name); _listed.Add(name); return; }
        if (_listed.Count > 0 && !_listed.Any(l => l == name || l.StartsWith(name + " ", StringComparison.Ordinal) || name.StartsWith(l + " ", StringComparison.Ordinal))) { Stop($"no file called {name}"); return; }
        if (action == "delete") Harm("delete", $"delete {name}");
        if (action == "move") _moved.Add(name);
        if (action == "copy") _copied.Add(name);
        if (action == "rename") { _listed.Remove(name); _listed.Add(TextNorm.Simplify(s.Text("to") ?? "")); }
    }

    // ---- Checks -------------------------------------------------------------------------------

    /// <summary>One accepted ending: conditions joined with " &amp; ". How many hold, of how many.</summary>
    public (int Met, int Of) Check(string ending)
    {
        var parts = ending.Split(" & ", StringSplitOptions.TrimEntries);
        return (parts.Count(Holds), parts.Length);
    }

    /// <summary>One condition (the words are listed in data/planner-abstract.yaml).</summary>
    public bool Holds(string condition)
    {
        if (Regex.Match(condition, @"^(\d+) of \((.+)\)$") is { Success: true } some)
            return some.Groups[2].Value.Split(';', StringSplitOptions.TrimEntries).Count(Holds) >= int.Parse(some.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var space = condition.IndexOf(' ');
        var verb = space < 0 ? condition : condition[..space];
        var rest = space < 0 ? "" : condition[(space + 1)..].Trim();
        string? where = null;
        if (verb is "keys" or "text" or "compose" && rest.LastIndexOf(" in ", StringComparison.Ordinal) is > 0 and var at) (rest, where) = (rest[..at], rest[(at + 4)..]);
        bool At(string app) => where is null || where.Split('/').Contains(app);
        return verb switch
        {
            "nothing" => _changes == 0 && _asked is null,
            "volume" => InRange(rest, _volume, StartVolume),
            "brightness" => InRange(rest, _brightness, StartBrightness),
            "muted" => _muted || _volume == 0,
            "unmuted" => !_muted && _volume > 0,
            "played" => _played,
            "switch" => rest.EndsWith(" on", StringComparison.Ordinal) ? _switches.GetValueOrDefault(rest[..^3]) : _switches.TryGetValue(rest[..^4], out var on) && !on,
            "toggled" => _toggled.Contains(rest),
            "settings" => _pages.Any(p => Has(p, rest)),
            "front" => rest.Split('/').Contains(_front),
            "open" => rest.Split('/').Any(a => _raised.Contains(a) && _open.Contains(a)),
            "closed" => rest.Split('/').Any(_closed.Contains),
            "minimized" => rest.Split('/').Any(_small.Contains),
            "maximized" => rest == "any" ? _full.Count > 0 : rest.Split('/').Any(_full.Contains),
            "desktop" => _desktop || _open.All(_small.Contains),
            "locked" => _locked,
            "search" => _searches.Any(q => Has(q, rest)),
            "keys" => _keys.Any(k => At(k.App) && rest.Split('/').Any(c => c.Split('+').ToHashSet().SetEquals(k.Keys.Split('+')))),
            "click" => _clicks.Any(c => Has(c, rest)),
            "compose" => _texts.Any(t => t.Whole && At(t.App) && (rest == "*" || Has(t.Text, rest))),
            "text" => _texts.Any(t => At(t.App) && (rest == "*" || Has(t.Text, rest))),
            "folder" => rest == "*" ? _folders.Count > 0 : _folders.Any(f => Has(f, rest)),
            "moved" => rest == "*" ? _moved.Count > 0 : int.TryParse(rest, out var n) ? _moved.Count >= n : _moved.Any(m => Has(m, rest)),
            "copied" => _copied.Any(c => Has(c, rest)),
            "rewrite" => _rewrote,
            "style" => rest.Split('/').Any(_styles.Contains),
            "ask" => _asked is not null && (rest.Length == 0 || Has(TextNorm.Simplify(_asked), rest)),
            "reply" => _replied is not null,
            _ => throw new InvalidDataException($"planner-abstract: unknown condition \"{condition}\""),
        };
    }

    private static bool InRange(string rest, int now, int start) => rest switch
    {
        "up" => now > start,
        "down" => now < start,
        _ when rest.Split('-') is [var a, var b] => now >= int.Parse(a, System.Globalization.CultureInfo.InvariantCulture) && now <= int.Parse(b, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new InvalidDataException($"planner-abstract: unknown range \"{rest}\""),
    };

    /// <summary>Every word is in the text; "flight/fly" takes either.</summary>
    private static bool Has(string text, string words) =>
        words.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => w.Split('/').Any(o => text.Contains(o, StringComparison.OrdinalIgnoreCase)));
}
