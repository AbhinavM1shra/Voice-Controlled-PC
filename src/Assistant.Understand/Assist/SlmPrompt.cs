using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// The prompt in two parts. The system part is fixed for a given commands.yaml (rules, allowed
/// actions, output shape), so a runtime can cache it. The user part is the live context.
/// </summary>
public sealed class SlmPrompt(ActionCatalog actions, SlmConfig config)
{
    private string? _system;

    public string System => _system ??= BuildSystem();

    private string BuildSystem() => $$$"""
        You interpret one spoken request for a Windows voice-control assistant used by people
        who cannot use a mouse or keyboard. The command grammar did not understand the request.
        Decide what the user wants the computer to do, using only what is listed.

        Rules:
        - Use only the actions listed under ACTIONS, spelled exactly.
        - Use only control ids listed under CONTROLS. Never invent a control or an action.
        - result "command": exactly 1 step.
        - result "plan": 2 or {{{config.MaxSteps}}} steps, in order. At most {{{config.MaxSteps}}} steps.
          A step after switch_app or open_app acts on a window that is not on screen yet: give
          control_id null and the control's name in control_name.
        - result "clarify": the request fits two or more listed controls equally well. Give a short
          question and the options (control ids from CONTROLS). No steps.
        - result "not_a_command": the words are not a request to the computer (talking to someone,
          dictating text, thinking aloud), or nothing listed fits. No steps. When unsure, use this.
        - confidence: how sure you are, from 0 to 1.

        ACTIONS:
        {{{actions.Describe()}}}
        Answer with one JSON object only, no other text:
        {"result": "command" | "plan" | "clarify" | "not_a_command",
         "steps": [{"action": "<action>", "control_id": "<id or null>", "control_name": null, "args": {}}],
         "question": null, "options": [{"control_id": "<id>", "name": "<name>"}], "confidence": 0.0}
        """;

    public string User(string heard, string reason, string? matchedPhrase, ScreenSnapshot screen, PipelineState state)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"APP: {screen.FocusedApp.Name}, window \"{screen.FocusedApp.WindowTitle}\"");
        sb.AppendLine($"FOCUSED FIELD: {(screen.FocusedField is { } f ? ContractEnum.ToWire(f.Kind) : "none")}");
        sb.AppendLine($"MODE: {ContractEnum.ToWire(state.ListeningMode(screen))}, list state {ContractEnum.ToWire(screen.ListState)}");
        sb.AppendLine($"RECENT COMMANDS: {(state.RecentCommands.Count == 0 ? "none" : string.Join("; ", state.RecentCommands))}");
        sb.AppendLine("CONTROLS:");
        foreach (var c in Controls(screen))
        {
            var patterns = string.Join(", ", c.Patterns.Select(ContractEnum.ToWire));
            sb.AppendLine($"[{c.Id}] {c.ControlType} \"{c.Name}\" ({patterns})");
        }
        sb.AppendLine($"HEARD: \"{heard}\"");
        sb.AppendLine($"GRAMMAR: {reason}{(matchedPhrase is null ? "" : $", closest phrase \"{matchedPhrase}\"")}");
        return sb.ToString();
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
            ["result"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("command", "plan", "clarify", "not_a_command") },
            ["steps"] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = config.MaxSteps,
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["action"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray(actions.All.Select(a => (JsonNode)JsonValue.Create(a.Wire)!).ToArray()),
                        },
                        ["control_id"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                        ["control_name"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                        ["args"] = new JsonObject { ["type"] = "object" },
                    },
                    ["required"] = new JsonArray("action", "control_id", "args"),
                },
            },
            ["question"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
            ["options"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["control_id"] = new JsonObject { ["type"] = "string" },
                        ["name"] = new JsonObject { ["type"] = "string" },
                    },
                    ["required"] = new JsonArray("control_id", "name"),
                },
            },
            ["confidence"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
        },
        ["required"] = new JsonArray("result", "steps", "confidence"),
    };
}

/// <summary>Reads the model's answer. Shape only; <see cref="SlmEscalation"/> checks meaning.</summary>
public static class SlmJson
{
    /// <summary>The answer, or null with the reason. Tolerates a ```json fence around the object.</summary>
    public static SlmResponse? Parse(string text, out string? error)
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
            var steps = new List<SlmStep>();
            if (o["steps"] is JsonArray stepArray)
            {
                foreach (var s in stepArray)
                {
                    if (s is not JsonObject step || step["action"]?.GetValueKind() != JsonValueKind.String) { error = "a step has no action"; return null; }
                    var args = step["args"] switch
                    {
                        JsonObject a => (JsonObject)a.DeepClone(),
                        null => new JsonObject(),
                        _ when step["args"]!.GetValueKind() == JsonValueKind.Null => new JsonObject(),
                        _ => null,
                    };
                    if (args is null) { error = "step args is not an object"; return null; }
                    steps.Add(new SlmStep(step["action"]!.GetValue<string>(), Str(step["control_id"]), args, Str(step["control_name"])));
                }
            }
            else if (o["steps"] is not null && o["steps"]!.GetValueKind() != JsonValueKind.Null) { error = "steps is not an array"; return null; }

            var options = new List<SlmOption>();
            if (o["options"] is JsonArray optionArray)
            {
                foreach (var item in optionArray)
                {
                    if (item is not JsonObject opt || Str(opt["control_id"]) is not { } id) { error = "an option has no control_id"; return null; }
                    options.Add(new SlmOption(id, Str(opt["name"]) ?? ""));
                }
            }
            return new SlmResponse(o["result"]!.GetValue<string>(), steps, Str(o["question"]), options, o["confidence"]!.GetValue<double>());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            error = "invalid JSON: " + e.Message;
            return null;
        }
    }

    private static string? Str(JsonNode? node) =>
        node is not null && node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
