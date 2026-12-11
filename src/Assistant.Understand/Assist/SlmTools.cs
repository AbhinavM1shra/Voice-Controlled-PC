using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// Block 6b with tool calls (issue 7, decision 5): one function per contract action the SLM may
/// use, built from commands.yaml through <see cref="ActionCatalog"/>, so the functions, the
/// validator and the grammar can never drift apart. A function's parameters are what that action
/// can carry: the control (an enum of this screen's usable control ids, so the model cannot
/// invent one), the fixed args of its commands as enums ("direction": up | down), an amount, an
/// app. Actions whose commands are all in slm.menu_exclude, that are not valid in the list state,
/// that need a field when none has focus, or that need a control none on screen supports are left
/// out. Several calls in one answer are a plan, in order.
/// </summary>
public sealed partial class SlmTools(ActionCatalog actions, SlmPrompt prompt, SlmConfig config)
{
    // Qwen3-4B (OVMS hermes3 tool parser). Thinking is switched off per request
    // (chat_template_kwargs enable_thinking false) and any <think> block is ignored anyway.
    public string System => $"""
        You control a Windows PC for a person who cannot use a mouse or keyboard. They said something
        the command grammar did not understand. If the words are a request to the computer, call the
        functions that do it, in the order they should happen: one call for one action, at most
        {config.MaxPlanSteps} calls. Use only control ids listed under CONTROLS. The user may say a
        request in other words: "hit the send button" is invoke on the Send control.
        Break a request with several parts into one call per part, in order: "maximize chrome"
        is maximize_window with app "chrome"; "minimize chrome then maximize it" is minimize_window
        then maximize_window, both with app "chrome". Give "app" only for an app that is not the
        one in front (APP). Call functions only by their exact names.
        CONTROLS are only this window's. When the request goes on in another app, call open_app or
        switch_app, then {ContinueTool} for the rest: you will be shown the new window's controls.
        If the words are not a request to the computer (talking to someone, dictating text, thinking
        aloud) or no function fits, call no function and answer: none
        """;

    /// <summary>The functions for this screen, in commands.yaml order.</summary>
    public JsonArray Tools(ScreenSnapshot screen)
    {
        var controls = prompt.Controls(screen);
        var tools = new JsonArray();
        foreach (var spec in Usable(screen))
        {
            var properties = new JsonObject();
            var required = new JsonArray();
            if (spec.Control != ControlUse.Forbidden)
            {
                var ids = controls.Where(c => spec.RequiredPattern is not { } p || c.Patterns.Contains(p)).Select(c => (JsonNode?)c.Id).ToArray();
                if (ids.Length == 0 && spec.Control == ControlUse.Required) continue;
                if (ids.Length > 0)
                {
                    properties["control"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(ids), ["description"] = "id of the control, from CONTROLS" };
                    if (spec.Control == ControlUse.Required) required.Add("control");
                }
            }
            var fixedSets = FixedArgs(spec, screen);
            foreach (var key in fixedSets.SelectMany(a => a.Select(p => p.Key)).Distinct(StringComparer.Ordinal))
            {
                var values = fixedSets.Where(a => a.ContainsKey(key)).Select(a => a[key]?.ToJsonString()).Distinct().Select(v => JsonNode.Parse(v!)).ToArray();
                properties[key] = new JsonObject { ["type"] = TypeOf(values[0]), ["enum"] = new JsonArray(values) };
                if (fixedSets.All(a => a.ContainsKey(key))) required.Add(key);
            }
            if (spec.TakesAmount) properties["amount"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 999, ["description"] = "a number the user said" };
            if (spec.TakesApp)
            {
                properties["app"] = new JsonObject { ["type"] = "string", ["description"] = "the app's name as the user said it" };
                required.Add("app");
            }
            else if (ActsOnOtherApps(spec))
            {
                // Field run 10 Dec: "maximize chrome" with Claude in front. The step becomes
                // switch_app, then this action (SlmEscalation expands it).
                properties["app"] = new JsonObject { ["type"] = "string", ["description"] = "only for another app than the one in front: its name as the user said it" };
            }
            tools.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = spec.Wire,
                    ["description"] = $"Said as: {string.Join("; ", spec.Phrases.Take(4))}",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = properties,
                        ["required"] = required,
                        ["additionalProperties"] = false,
                    },
                },
            });
        }
        tools.Add(new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = ContinueTool,
                ["description"] = "After open_app or switch_app: the rest of the request happens in that app. Call it last; its controls are shown next.",
                ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray(), ["additionalProperties"] = false },
            },
        });
        return tools;
    }

    /// <summary>The pseudo-function that ends a first round: run what came before, then ask again on the new window.</summary>
    public const string ContinueTool = "continue_in_new_window";

    /// <summary>
    /// An action on whatever is in front (the window or the focused field) that names no app and
    /// needs no control: it can be aimed at another app by switching to it first.
    /// </summary>
    public static bool ActsOnOtherApps(ActionSpec spec) =>
        !spec.TakesApp && spec.Control != ControlUse.Required && spec.Target is CommandTarget.FocusedWindow or CommandTarget.FocusedField;

    /// <summary>The live part: what depends only on the screen first (so a prewarm is reused), then recent commands and the words.</summary>
    public string User(string heard, ScreenSnapshot screen, PipelineState state) =>
        ScreenPart(screen)
        + $"RECENT COMMANDS: {(state.RecentCommands.Count == 0 ? "none" : string.Join("; ", state.RecentCommands))}\n"
        + $"HEARD: \"{heard}\"\n";

    public string ScreenPart(ScreenSnapshot screen)
    {
        var sb = new StringBuilder();
        sb.Append($"APP: {screen.FocusedApp.Name}, window \"{screen.FocusedApp.WindowTitle}\"\n");
        sb.Append($"FOCUSED FIELD: {(screen.FocusedField is { } f ? ContractEnum.ToWire(f.Kind) : "none")}\n");
        if (screen.ListState != ListState.None) sb.Append($"LIST: {ContractEnum.ToWire(screen.ListState)}\n");
        sb.Append("CONTROLS:\n");
        foreach (var c in prompt.Controls(screen)) sb.Append($"{c.Id}: {c.Name} ({c.ControlType})\n");
        return sb.ToString();
    }

    /// <summary>The actions offered on this screen (see the class summary).</summary>
    public IEnumerable<ActionSpec> Usable(ScreenSnapshot screen) =>
        actions.All.Where(spec => Commands(spec, screen).Any());

    private IEnumerable<CommandDef> Commands(ActionSpec spec, ScreenSnapshot screen) =>
        spec.Commands.Where(c => !config.MenuExclude.Contains(c.Id) && c.IsValidIn(screen.ListState)
            && !(c.Target == CommandTarget.FocusedField && screen.FocusedField is null));

    private List<JsonObject> FixedArgs(ActionSpec spec, ScreenSnapshot screen) =>
        Commands(spec, screen).Select(c => c.Args).DistinctBy(a => a.ToJsonString()).ToList();

    private static string TypeOf(JsonNode? value) => value?.GetValueKind() switch
    {
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Number => "number",
        _ => "string",
    };

    // ---- Reading the answer --------------------------------------------------------------------

    /// <summary>
    /// The calls: the server's tool_calls, or, when its parser left them in the text, Hermes
    /// &lt;tool_call&gt; blocks or a JSON object / array of {name, arguments}. A &lt;think&gt; block is
    /// dropped first. No calls and no JSON: not a command.
    /// </summary>
    public static IReadOnlyList<SlmToolCall> Calls(SlmToolReply reply)
    {
        if (reply.Calls.Count > 0) return reply.Calls;
        var text = ThinkBlock().Replace(reply.Content, "").Trim();
        var tagged = ToolCallTag().Matches(text).Select(m => m.Groups[1].Value).ToList();
        if (tagged.Count > 0)
        {
            SlmRepairs.Hit("calls read from the text (<tool_call> tags)");
            return [.. tagged.Select(ParseOne).OfType<SlmToolCall>()];
        }
        text = text.Trim('`').Trim();
        if (text.StartsWith("json", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();
        if (!(text.StartsWith('{') || text.StartsWith('['))) return [];
        try
        {
            var node = JsonNode.Parse(text);
            SlmRepairs.Hit("calls read from the text (JSON)");
            return node switch
            {
                JsonArray array => [.. array.Select(n => n is JsonObject o ? FromObject(o) : null).OfType<SlmToolCall>()],
                JsonObject one when FromObject(one) is { } call => [call],
                _ => [],
            };
        }
        catch (JsonException)
        {
            return [new SlmToolCall("", null, text)]; // JSON that does not parse: rejected as invalid, not ignored
        }
    }

    private static SlmToolCall? ParseOne(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject o ? FromObject(o) : new SlmToolCall("", null, json);
        }
        catch (JsonException)
        {
            return new SlmToolCall("", null, json);
        }
    }

    private static SlmToolCall? FromObject(JsonObject o)
    {
        var fn = o["function"] as JsonObject ?? o;
        if (fn["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name)) return null;
        return Call(name, fn["arguments"] ?? fn["parameters"]);
    }

    /// <summary>arguments as OpenAI sends them (a JSON string), or as an object.</summary>
    public static SlmToolCall Call(string name, JsonNode? arguments)
    {
        if (arguments is null) return new SlmToolCall(name, new JsonObject(), "{}");
        if (arguments is JsonObject obj) return new SlmToolCall(name, (JsonObject)obj.DeepClone(), obj.ToJsonString());
        var raw = arguments is JsonValue v && v.TryGetValue<string>(out var s) ? s : arguments.ToJsonString();
        try
        {
            return new SlmToolCall(name, string.IsNullOrWhiteSpace(raw) ? new JsonObject() : JsonNode.Parse(raw) as JsonObject, raw);
        }
        catch (JsonException)
        {
            return new SlmToolCall(name, null, raw);
        }
    }

    /// <summary>
    /// A call against its function's JSON schema (the one in <paramref name="tools"/>): the
    /// function exists, arguments are an object, required keys are there, no others, each value
    /// has the type and is in the enum or range. Null when it fits.
    /// </summary>
    public static string? CheckAgainstSchema(SlmToolCall call, JsonArray tools)
    {
        var fn = tools.Select(t => t?["function"]).FirstOrDefault(f => f?["name"]?.GetValue<string>() == call.Name);
        if (fn is null) return $"function \"{call.Name}\" is not offered";
        if (call.Arguments is null) return $"{call.Name}: arguments are not a JSON object ({Short(call.RawArguments)})";
        var schema = fn["parameters"]!;
        var properties = schema["properties"]!.AsObject();
        foreach (var key in schema["required"]!.AsArray().Select(k => k!.GetValue<string>()))
        {
            if (!call.Arguments.ContainsKey(key)) return $"{call.Name}: missing \"{key}\"";
        }
        foreach (var (key, value) in call.Arguments)
        {
            if (properties[key] is not JsonObject p) return $"{call.Name}: \"{key}\" is not a parameter";
            var type = p["type"]!.GetValue<string>();
            var kind = value?.GetValueKind();
            var typeOk = type switch
            {
                "string" => kind == JsonValueKind.String,
                "integer" => kind == JsonValueKind.Number && double.TryParse(value!.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d),
                "number" => kind == JsonValueKind.Number,
                "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
                _ => false,
            };
            if (!typeOk) return $"{call.Name}: \"{key}\" is not of type {type}";
            if (p["enum"] is JsonArray choices && !choices.Any(c => JsonNode.DeepEquals(c, value))) return $"{call.Name}: \"{key}\" {value!.ToJsonString()} is not one of {choices.ToJsonString()}";
            if (type == "integer")
            {
                var n = double.Parse(value!.ToJsonString(), CultureInfo.InvariantCulture);
                if (p["minimum"] is { } min && n < min.GetValue<int>() || p["maximum"] is { } max && n > max.GetValue<int>()) return $"{call.Name}: \"{key}\" {n} is out of range";
            }
            if (type == "string" && string.IsNullOrWhiteSpace(value!.GetValue<string>())) return $"{call.Name}: \"{key}\" is empty";
        }
        return null;
    }

    /// <summary>
    /// The call under its offered name. A name that is not offered but is the first word of
    /// exactly one offered function ("close" -> close_window, "switch" -> switch_app) is read as
    /// that function (field run 10 Dec 2026: Qwen3-4B called close({}) for "close notepad").
    /// Otherwise the call is returned as it came, and the schema check rejects it.
    /// </summary>
    public static SlmToolCall Resolve(SlmToolCall call, JsonArray tools)
    {
        var names = tools.Select(t => t?["function"]?["name"]?.GetValue<string>()).OfType<string>().ToList();
        if (call.Name.Length == 0) return call;
        if (!names.Contains(call.Name))
        {
            var wanted = call.Name.Trim().ToLowerInvariant().Replace(' ', '_');
            var matches = names.Where(n => n.StartsWith(wanted + "_", StringComparison.Ordinal)).ToList();
            // close_app for close_window (live check, 10 Dec): the same verb, another noun.
            var verb = wanted.Split('_')[0];
            var sameVerb = names.Where(n => n.StartsWith(verb + "_", StringComparison.Ordinal)).ToList();
            if (names.Contains(wanted)) call = call with { Name = wanted };
            else if (matches.Count == 1) call = call with { Name = matches[0] };
            else if (matches.Count == 0 && sameVerb.Count == 1) call = call with { Name = sameVerb[0] };
        }
        // close({"window": "Notepad"}), maximize_window({"window": "cool"}) (field run 10 Dec): the
        // model names the window it means; read that as the app parameter where the function has one.
        if (call.Arguments is { } args && args.ContainsKey("window") && !args.ContainsKey("app")
            && tools.Select(t => t?["function"]).FirstOrDefault(f => f?["name"]?.GetValue<string>() == call.Name) is { } fn
            && fn["parameters"]?["properties"] is JsonObject props && props.ContainsKey("app") && !props.ContainsKey("window"))
        {
            var renamed = (JsonObject)args.DeepClone();
            var window = renamed["window"];
            renamed.Remove("window");
            renamed["app"] = window?.DeepClone();
            call = call with { Arguments = renamed, RawArguments = renamed.ToJsonString() };
        }
        return call;
    }

    /// <summary>A checked call as a step: the control apart, the rest as args.</summary>
    public static SlmStep Step(SlmToolCall call)
    {
        var args = (JsonObject)call.Arguments!.DeepClone();
        var control = args["control"]?.GetValue<string>();
        args.Remove("control");
        if (args["app"] is JsonValue app) args["app"] = app.GetValue<string>().Trim();
        return new SlmStep(call.Name, control, args);
    }

    private static string Short(string text) => text.Length <= 60 ? text : text[..60] + "...";

    [GeneratedRegex(@"<think>.*?(</think>|$)", RegexOptions.Singleline)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"<tool_call>\s*(.*?)\s*</tool_call>", RegexOptions.Singleline)]
    private static partial Regex ToolCallTag();
}
