using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Assistant.Understand.Assist;

/// <summary>
/// Reading the model's tool calls for block 6b: from the server's tool_calls or from the text, checked
/// against the tools that were offered. The tools themselves are <see cref="SlmPlanner"/>'s.
/// </summary>
public static partial class SlmTools
{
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
            // 14 Dec 2026: Qwen3 often closes the arguments and then writes more ("{"keys": "escape"}}"
            // and a stray word, or the same word over and over): the object it wrote first is the call.
            if (FirstObject(raw) is { } first)
            {
                SlmRepairs.Hit($"{name}: text after the arguments dropped");
                return new SlmToolCall(name, first, first.ToJsonString());
            }
            return new SlmToolCall(name, null, raw);
        }
    }

    /// <summary>The JSON object <paramref name="raw"/> starts with, whatever follows it; null if it does not start with a whole one.</summary>
    internal static JsonObject? FirstObject(string raw)
    {
        var text = raw.TrimStart();
        if (!text.StartsWith('{')) return null;
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text), new JsonReaderOptions { AllowTrailingCommas = true });
            return JsonNode.Parse(ref reader) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The call under its offered name. A name that is not offered but is the first word of
    /// exactly one offered function ("close" -> close_window, "switch" -> switch_app) is read as
    /// that function (field run 10 Dec 2026: Qwen3-4B called close({}) for "close notepad").
    /// Otherwise the call is returned as it came, and the planner rejects it.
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

    [GeneratedRegex(@"<think>.*?(</think>|$)", RegexOptions.Singleline)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"<tool_call>\s*(.*?)\s*</tool_call>", RegexOptions.Singleline)]
    private static partial Regex ToolCallTag();
}
