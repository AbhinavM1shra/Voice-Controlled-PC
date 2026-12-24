using System.Text;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// The prompt in two parts. The system part is fixed (the task, the rules), so a runtime can
/// cache it. The user part is the live context and a numbered menu of everything the user could
/// have meant on this screen, built from commands.yaml. The model answers with one menu number:
/// a small model picks from a list far better than it writes actions and control ids itself, it
/// cannot name anything that is not there, and one token takes about 40 ms.
/// </summary>
public sealed class SlmPrompt(ActionCatalog actions, SlmConfig config)
{
    // Tested on Phi-4-mini (OVMS, int4): with the answer capped at one token, this wording gets
    // the paraphrases right ("hit the send button", "make it bold"). Allowed more tokens, the model
    // writes on after the number ("6Applying the rules..."), which only costs time.
    public string System { get; } = """
        You help a voice-control assistant for people who cannot use a mouse or keyboard.
        The user said something the command grammar did not understand. Pick what they meant
        from the numbered MENU. The user may say a menu item in other words: "hit the send button"
        is "click Send", "go down a bit" is "scroll down".
        Answer with the menu number and nothing else.
        Answer 0 if the words are not a request to the computer (talking to someone, dictating
        text, thinking aloud) or nothing on the menu fits.
        Example answers: 6 or 0
        """;

    /// <summary>Asked only after the model picked an item with an &lt;app&gt; slot.</summary>
    public string AppSystem { get; } = """
        The user asked a voice assistant to switch to or open an app. Answer with the app's name only, nothing else.
        """;

    /// <summary>
    /// The live part. Everything up to the end of the menu depends only on the screen, so it is
    /// the same for every utterance on that screen and the server can reuse what it read (see
    /// <see cref="SlmEscalation.Prewarm"/>); recent commands and the words come after it.
    /// </summary>
    public string User(string heard, IReadOnlyList<MenuItem> menu, ScreenSnapshot screen, PipelineState state) =>
        ScreenPart(menu, screen)
        + $"RECENT COMMANDS: {(state.RecentCommands.Count == 0 ? "none" : string.Join("; ", state.RecentCommands))}\n"
        + $"HEARD: \"{heard}\"\n";

    /// <summary>The part of the user prompt that depends only on the screen.</summary>
    public string ScreenPart(IReadOnlyList<MenuItem> menu, ScreenSnapshot screen)
    {
        var sb = new StringBuilder();
        sb.Append($"APP: {screen.FocusedApp.Name}, window \"{screen.FocusedApp.WindowTitle}\"\n");
        sb.Append($"FOCUSED FIELD: {(screen.FocusedField is { } f ? ContractEnum.ToWire(f.Kind) : "none")}\n");
        if (screen.ListState != ListState.None) sb.Append($"LIST: {ContractEnum.ToWire(screen.ListState)}\n");
        sb.Append("MENU:\n");
        foreach (var item in menu) sb.Append($"{item.Number}. {item.Label}\n");
        return sb.ToString();
    }

    public string AppUser(string heard) => $"HEARD: \"{heard}\"\n";

    /// <summary>
    /// Every command live in normal mode and valid in the list state, except slm.menu_exclude
    /// and commands that act on a field when no field has focus. A command whose pattern has a
    /// &lt;control&gt; slot gives one item per usable control (one with the pattern the action
    /// needs); a command that can also be said without a control gives a control-less item too.
    /// <para>
    /// Block 6b: the control-less items come first (commands.yaml order), then the control items.
    /// On a real screen the control items run to 90-100 (click, expand, collapse, focus for up to
    /// slm.max_controls controls), and with them first "scroll down" was item 94-106. Phi-4-mini
    /// was then rarely sure of anything: "move down a little" got a wrong pick at p 0.12-0.14 on
    /// Chrome (110 items) and the Claude app (116), and once the word "down" (slm_invalid). With
    /// these items first, scroll down is item 7: "move down a little" got it at p 0.83 and 0.80,
    /// and speech that is not a command stayed below slm.min_answer_confidence (2026-12-09, OVMS
    /// GPU). It also makes the first items a menu of their own, with the same numbers, which
    /// <see cref="SlmEscalation.EscalateAsync"/> asks first. On its own, this order cost the
    /// suite's small made-up screens 2-3 rows (112-113 of 128 against 115; with the two
    /// questions, 115): the model sometimes answers the number on the line after the item it
    /// means ("make it bold" -> the item after "toggle Bold"). Writing the number after the
    /// label ("toggle Bold: 11") fixed that on the suite but picked wrong controls on real
    /// screens, so the "11. toggle Bold" layout stays.
    /// </para>
    /// </summary>
    public IReadOnlyList<MenuItem> Menu(ScreenSnapshot screen)
    {
        var controls = Controls(screen);
        var plainItems = new List<MenuItem>();
        var controlItems = new List<MenuItem>();
        foreach (var command in actions.Commands)
        {
            if (config.MenuExclude.Contains(command.Id) || !command.IsValidIn(screen.ListState)) continue;
            if (command.Target == CommandTarget.FocusedField && screen.FocusedField is null) continue;
            var spec = actions.SpecOf(command);
            if (command.Patterns.FirstOrDefault(p => p.Slot == SlotKind.Control) is { } withControl)
            {
                foreach (var c in controls.Where(c => spec.RequiredPattern is not { } p || c.Patterns.Contains(p)))
                    controlItems.Add(new MenuItem(0, withControl.Text.Replace("<control>", c.Name), spec, command, c));
            }
            if (command.Patterns.All(p => p.Slot == SlotKind.Control)) continue;
            var plain = command.Patterns.FirstOrDefault(p => p.Slot is null)
                ?? command.Patterns.First(p => p.Slot != SlotKind.Control);
            var label = plain.Text.Replace("<this>", "this").Replace("<number>", "").Trim();
            plainItems.Add(new MenuItem(0, label, spec, command, null));
        }
        return [.. plainItems.Concat(controlItems).Select((item, i) => item with { Number = i + 1 })];
    }

    /// <summary>
    /// Enabled controls with at least one pattern, nearest to the focus first, at most
    /// max_controls. Never a password field.
    /// </summary>
    public IReadOnlyList<ControlInfo> Controls(ScreenSnapshot screen)
    {
        var focusId = Targets.FocusedField(screen)?.ControlId;
        var focus = screen.Controls.FirstOrDefault(c => c.Id == focusId)
            ?? screen.Controls.FirstOrDefault(c => c.Patterns.Contains(ControlPattern.Window));
        var (fx, fy) = focus is null ? (0.0, 0.0) : Centre(focus);
        return screen.Controls
            .Where(c => c.Enabled && c.Patterns.Count > 0 && !IsPassword(c, screen))
            // Forty lines "Delete" tell the model no more than one, and would push out what else is there.
            .DistinctBy(c => $"{c.Name}|{c.ControlType}|{c.Landmark}", StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => { var (x, y) = Centre(c); return (x - fx) * (x - fx) + (y - fy) * (y - fy); })
            .Take(config.MaxControls)
            .ToList();
    }

    private static bool IsPassword(ControlInfo c, ScreenSnapshot screen) =>
        (screen.FocusedField is { IsPassword: true } f && c.Name == f.Name)
        || c.Name.Contains("password", StringComparison.OrdinalIgnoreCase);

    private static (double X, double Y) Centre(ControlInfo c) =>
        c.Rect.Count == 4 ? (c.Rect[0] + c.Rect[2] / 2.0, c.Rect[1] + c.Rect[3] / 2.0) : (0, 0);

}

/// <summary>Reads the model's short answers. Shape only; <see cref="SlmEscalation"/> checks meaning.</summary>
public static class SlmText
{
    // Block 6b: the prompt asks for 0 when nothing fits, but Phi-4-mini sometimes writes the word
    // instead ("hello hello hello" -> "none", 2026-12-09), which then counted as slm_invalid.
    private static readonly HashSet<string> NoneWords = new(StringComparer.OrdinalIgnoreCase) { "none", "nothing", "no", "zero", "null" };

    /// <summary>The number the answer starts with ("6", " 12", "6. click Send"); 0 for a word meaning none ("none", "Nothing."); else null.</summary>
    public static int? MenuNumber(string text)
    {
        var start = text.TrimStart();
        var digits = new string([.. start.TakeWhile(char.IsAsciiDigit)]);
        if (digits.Length is > 0 and <= 4) return int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        return NoneWords.Contains(new string([.. start.TakeWhile(char.IsAsciiLetter)])) ? 0 : null;
    }

    /// <summary>An app name from "WhatsApp." or "\"Calculator\"": first line, outer quotes and end punctuation gone; null if empty.</summary>
    public static string? AppName(string text)
    {
        var line = text.Split('\n')[0].Trim().Trim('"', '\'', '`').TrimEnd('.', '!', ',', ';', ':').Trim();
        return line.Length == 0 ? null : line;
    }
}
