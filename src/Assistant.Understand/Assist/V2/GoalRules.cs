using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist.V2;

/// <summary>
/// What a goal's plan may do without being asked (slm.goal_lane, 22 Dec 2026). SlmPlanner.KeepSaid keeps a step whose
/// words were said; for "someone is coming to look at my screen" that is no step at all. Here the measure is whether a
/// step can be taken back: opening, settings, switches, sound, light, windows, a new tab and a search run; a plan with a
/// step that loses, sends, spends, locks out or cuts off is put to the person first (<see cref="WhyAsk"/>), whole, by
/// Block 9's own question. Its rules on risky controls and keys still hold for every step after that.
/// </summary>
public static class GoalRules
{
    private static readonly string[] Documents = ["word", "notepad", "excel", "powerpoint", "onenote"];
    private static readonly string[] Chats = ["teams", "whatsapp", "slack", "discord", "skype", "messages", "phone link"];
    private static readonly string[] Browsers = ["chrome", "edge", "firefox", "browser"];

    /// <summary>A control with one of these words sends, deletes, buys, closes, or touches the account or a backup.</summary>
    private static readonly HashSet<string> RiskyNames = new(StringComparer.Ordinal)
    {
        "send", "submit", "post", "publish", "share", "delete", "remove", "erase", "empty", "discard", "wipe", "reset", "uninstall", "buy", "pay", "purchase", "order",
        "checkout", "book", "subscribe", "backup", "account", "onedrive", "close", "exit", "logout", "transfer", "accept", "install",
    };

    private static readonly string[] RiskyPhrases = ["sign in", "sign out", "sign up", "sign off", "log in", "log out", "back up", "check out", "shut down"];

    private static readonly HashSet<string> Flying = new(StringComparer.Ordinal)
        { "plane", "planes", "airplane", "aeroplane", "flight", "flights", "fly", "flying", "airport", "boarding", "takeoff", "cabin", "airborne", "aircraft" };

    private static string Combo(PlannedStep step) => step.Tool == SlmPlanner.PressKeys && SlmPlanner.Keys(step.Text("keys")) is { } k ? string.Join('+', k) : "";

    private static bool Is(string? app, string[] family) => app is not null && TextNorm.Parts(TextNorm.Simplify(app)) is var words && family.Any(f => TextNorm.Parts(f).All(words.Contains));

    private static bool Writes(PlannedStep step) => step.Tool is SlmPlanner.TypeText or SlmPlanner.Compose || Combo(step) == "ctrl+v";

    /// <summary>
    /// The plan with a new document opened before anything is written in Word, Excel, PowerPoint or Notepad: what is open
    /// there is the person's own. Not when the plan has made one, has moved the cursor to a box of the app's (find, a
    /// click), or the words are about adding to what is there.
    /// </summary>
    public static IReadOnlyList<PlannedStep> InNewDocument(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot screen)
    {
        var said = TextNorm.Parts(TextNorm.Simplify(heard));
        if (said.Any(w => w is "add" or "here" or "end")) return steps;
        var result = new List<PlannedStep>();
        var app = screen.FocusedApp.Name;
        var ready = false;
        foreach (var step in steps)
        {
            if (Opened(step) is { } opened) (app, ready) = (opened, false);
            else if (step.Tool is SlmPlanner.Click or SlmPlanner.FocusField || Combo(step) is "ctrl+n" or "ctrl+f" or "ctrl+l" or "ctrl+h" or "f2") ready = true;
            if (Writes(step) && !ready && !SlmPlanner.FromRecipe(step) && Is(app, Documents))
            {
                SlmRepairs.Hit("goal: a new document before writing");
                result.Add(new PlannedStep(SlmPlanner.PressKeys, new JsonObject { ["keys"] = "ctrl+n" }));
                ready = true;
            }
            result.Add(step);
        }
        return result;
    }

    private static string? Opened(PlannedStep step) => step.Tool switch
    {
        SlmPlanner.OpenApp or SlmPlanner.SwitchApp => step.Text("app"),
        SlmPlanner.Open => "Settings",
        _ => null,
    };

    /// <summary>The first step that may not run on a guess, in a few words for the log and the bench; null when all may.</summary>
    public static string? WhyAsk(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot screen)
    {
        var app = screen.FocusedApp.Name;
        var selected = false;
        var typed = false;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (Opened(step) is { } opened) (app, selected, typed) = (opened, false, false);
            var keys = Combo(step);
            switch (step.Tool)
            {
                case SlmPlanner.Window when step.Text("action")?.ToLowerInvariant() == "close":
                    return $"closes {step.Text("app") ?? app}";
                case SlmPlanner.Click or SlmPlanner.UiInvoke or SlmPlanner.UiSelect when Risky(step.Text("name") ?? step.Text("target") ?? ""):
                    return $"presses \"{step.Text("name") ?? step.Text("target")}\"";
                case SlmPlanner.UiToggle when TextNorm.Simplify(step.Text("target") ?? "") is var what && step.Text("state") is { } state:
                    if (state == "on" && what is "airplane mode" or "aeroplane mode" or "flight mode" && !TextNorm.Parts(TextNorm.Simplify(heard)).Any(Flying.Contains)) return "turns airplane mode on";
                    if (state == "off" && IsWifi(what) && !steps.Skip(i + 1).Any(s => s.Tool == SlmPlanner.UiToggle && IsWifi(TextNorm.Simplify(s.Text("target") ?? "")) && s.Text("state") == "on")) return "turns wifi off";
                    break;
                case SlmPlanner.SelectAll:
                    selected = true;
                    break;
                case SlmPlanner.PressKeys:
                    if (keys == "ctrl+a") selected = true;
                    else if (keys is "win+l") return "locks the PC";
                    else if (keys is "alt+f4" or "ctrl+q" or "ctrl+shift+w") return $"closes {app}";
                    else if (keys is "ctrl+w" or "ctrl+f4" && !Is(app, Browsers)) return $"closes a document in {app}";
                    else if (keys is "ctrl+enter" or "alt+s" || keys == "enter" && typed && Is(app, Chats)) return "sends a message";
                    else if (keys.EndsWith("delete", StringComparison.Ordinal)) return "deletes";
                    else if (selected && keys is "backspace" or "ctrl+x" or "ctrl+v") return "replaces everything written";
                    else if (keys is "ctrl+n" or "ctrl+t" or "ctrl+l" or "ctrl+f") selected = false;
                    break;
                case SlmPlanner.TypeText or SlmPlanner.Compose or SlmPlanner.UiSetValue:
                    if (selected && !Is(app, Browsers)) return "replaces everything written";
                    typed = true;
                    break;
                case SlmPlanner.Rewrite:
                    return "replaces what was written";
            }
        }
        return null;
    }

    private static bool IsWifi(string name) => name is "wifi" or "wi fi" or "wireless";

    private static bool Risky(string control)
    {
        var name = TextNorm.Simplify(control);
        var words = TextNorm.Parts(name);
        return words.Any(RiskyNames.Contains) || RiskyPhrases.Any(p => $" {string.Join(' ', words)} ".Contains($" {p} ", StringComparison.Ordinal));
    }
}
