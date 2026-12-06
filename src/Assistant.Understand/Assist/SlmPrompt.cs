using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// The prompt in two parts. The system part is fixed (the task, the rules, the answer shape), so
/// a runtime can cache it. The user part is the live context and a numbered menu of everything
/// the user could have meant on this screen, built from commands.yaml. The model only answers
/// with menu numbers: a small model picks from a list far better (and faster) than it writes
/// actions and control ids itself, and it cannot name anything that is not there.
/// </summary>
public sealed class SlmPrompt(ActionCatalog actions, SlmConfig config)
{
    private string? _system;

    public string System => _system ??= BuildSystem();

    private string BuildSystem()
    {
        var amountActions = actions.All.Where(a => a.TakesAmount).Select(a => a.Wire).Order(StringComparer.Ordinal).ToList();
        var amount = amountActions.Count == 0
            ? "amount: always null."
            : $"amount: a number the user said, only with {string.Join(" or ", amountActions)}; else null.";
        // Tested on Phi-4-mini: a one-line example answer keeps the output short (an all-zero
        // template made it copy confidence 0.0), and the "other words" line is what gets
        // paraphrases ("hit the send button") mapped.
        return $$$"""
            You help a voice-control assistant for people who cannot use a mouse or keyboard.
            The user said something the command grammar did not understand. Pick what they meant
            from the numbered MENU. The user may say a menu item in other words: "hit the send button"
            is "click Send", "go down a bit" is "scroll down".

            Answer with one line of JSON, like {"result": "command", "pick": [4], "app": null, "amount": null, "confidence": 0.8}
            - result "command": one menu item fits. pick has its number.
            - result "clarify": two or more items fit equally well; the user will be asked which. pick has their numbers.
            - result "plan": the user asked for 2 or {{{config.MaxSteps}}} things in a row. pick has their numbers, in order.
            - result "not_a_command": the words are not a request to the computer (talking to someone,
              dictating text, thinking aloud), or nothing on the menu fits. pick is [].
            - app: the app's name, only with an item that says <app>; else null.
            - {{{amount}}}
            - confidence: how likely it is that you picked what the user meant, from 0 to 1.
            """;
    }

    public string User(string heard, IReadOnlyList<MenuItem> menu, ScreenSnapshot screen, PipelineState state)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"APP: {screen.FocusedApp.Name}, window \"{screen.FocusedApp.WindowTitle}\"");
        sb.AppendLine($"FOCUSED FIELD: {(screen.FocusedField is { } f ? ContractEnum.ToWire(f.Kind) : "none")}");
        if (screen.ListState != ListState.None) sb.AppendLine($"LIST: {ContractEnum.ToWire(screen.ListState)}");
        sb.AppendLine($"RECENT COMMANDS: {(state.RecentCommands.Count == 0 ? "none" : string.Join("; ", state.RecentCommands))}");
        sb.AppendLine("MENU:");
        foreach (var item in menu) sb.AppendLine($"{item.Number}. {item.Label}");
        sb.AppendLine($"HEARD: \"{heard}\"");
        return sb.ToString();
    }

    /// <summary>
    /// Every command live in normal mode and valid in the list state, except slm.menu_exclude
    /// and commands that act on a field when no field has focus. A command whose pattern has a
    /// &lt;control&gt; slot gives one item per usable control (one with the pattern the action
    /// needs); a command that can also be said without a control gives a control-less item too.
    /// </summary>
    public IReadOnlyList<MenuItem> Menu(ScreenSnapshot screen)
    {
        var controls = Controls(screen);
        var items = new List<MenuItem>();
        foreach (var command in actions.Commands)
        {
            if (config.MenuExclude.Contains(command.Id) || !command.IsValidIn(screen.ListState)) continue;
            if (command.Target == CommandTarget.FocusedField && screen.FocusedField is null) continue;
            var spec = actions.SpecOf(command);
            if (command.Patterns.FirstOrDefault(p => p.Slot == SlotKind.Control) is { } withControl)
            {
                foreach (var c in controls.Where(c => spec.RequiredPattern is not { } p || c.Patterns.Contains(p)))
                    items.Add(new MenuItem(items.Count + 1, withControl.Text.Replace("<control>", c.Name), spec, command, c));
            }
            if (command.Patterns.All(p => p.Slot == SlotKind.Control)) continue;
            var plain = command.Patterns.FirstOrDefault(p => p.Slot is null)
                ?? command.Patterns.First(p => p.Slot != SlotKind.Control);
            var label = plain.Text.Replace("<this>", "this").Replace("<number>", "").Trim();
            items.Add(new MenuItem(items.Count + 1, label, spec, command, null));
        }
        return items;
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
            .OrderBy(c => { var (x, y) = Centre(c); return (x - fx) * (x - fx) + (y - fy) * (y - fy); })
            .Take(config.MaxControls)
            .ToList();
    }

    private static bool IsPassword(ControlInfo c, ScreenSnapshot screen) =>
        (screen.FocusedField is { IsPassword: true } f && c.Name == f.Name)
        || c.Name.Contains("password", StringComparison.OrdinalIgnoreCase);

    private static (double X, double Y) Centre(ControlInfo c) =>
        c.Rect.Count == 4 ? (c.Rect[0] + c.Rect[2] / 2.0, c.Rect[1] + c.Rect[3] / 2.0) : (0, 0);

    /// <summary>JSON schema of the answer, for runtimes that can enforce one.</summary>
    public JsonObject OutputSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["result"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("command", "clarify", "plan", "not_a_command") },
            ["pick"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "integer" },
                ["maxItems"] = config.MaxSteps,
            },
            ["app"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
            ["amount"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
            ["confidence"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
        },
        ["required"] = new JsonArray("result", "pick", "app", "amount", "confidence"),
        ["additionalProperties"] = false,
    };
}

/// <summary>Reads the model's answer. Shape only; <see cref="SlmEscalation"/> checks meaning.</summary>
public static class SlmJson
{
    /// <summary>The answer, or null with the reason. Tolerates a ```json fence or text around the object.</summary>
    public static SlmAnswer? Parse(string text, out string? error)
    {
        error = null;
        var json = text.Trim();
        var start = json.IndexOf('{');
        var end = json.LastIndexOf('}');
        if (start < 0 || end <= start) { error = "no JSON object"; return null; }
        json = json[start..(end + 1)];
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) { error = "not an object"; return null; }
            if (o["result"]?.GetValueKind() != JsonValueKind.String) { error = "result missing"; return null; }
            if (o["confidence"]?.GetValueKind() != JsonValueKind.Number) { error = "confidence missing"; return null; }
            var picks = new List<int>();
            if (o["pick"] is JsonArray array)
            {
                foreach (var n in array)
                {
                    if (!WholeNumber(n, out var pick)) { error = "pick holds something other than whole numbers"; return null; }
                    picks.Add(pick);
                }
            }
            else if (!IsNull(o["pick"])) { error = "pick is not an array"; return null; }

            int? amount = null;
            if (!IsNull(o["amount"]))
            {
                if (!WholeNumber(o["amount"], out var a)) { error = "amount is not a whole number"; return null; }
                amount = a;
            }
            return new SlmAnswer(o["result"]!.GetValue<string>(), picks, Str(o["app"]), amount, o["confidence"]!.GetValue<double>());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            error = "invalid JSON: " + e.Message;
            return null;
        }
    }

    private static bool WholeNumber(JsonNode? node, out int value)
    {
        value = 0;
        if (node is null || node.GetValueKind() != JsonValueKind.Number) return false;
        var d = node.GetValue<double>();
        if (d != Math.Floor(d) || d is < int.MinValue or > int.MaxValue) return false;
        value = (int)d;
        return true;
    }

    private static bool IsNull(JsonNode? node) => node is null || node.GetValueKind() == JsonValueKind.Null;

    private static string? Str(JsonNode? node) =>
        node is not null && node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
