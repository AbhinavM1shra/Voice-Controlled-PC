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
    /// dropped first. No calls and no JSON: not a command. Calls the server left in the text after a
    /// call's arguments (<see cref="SlmToolCall.After"/>) are read too (<see cref="WithHidden"/>).
    /// </summary>
    public static IReadOnlyList<SlmToolCall> Calls(SlmToolReply reply)
    {
        if (reply.Calls.Count > 0) return WithHidden(reply.Calls);
        var text = ThinkBlock().Replace(reply.Content, "").Trim();
        var tagged = ToolCallTag().Matches(text).Select(m => m.Groups[1].Value).ToList();
        if (tagged.Count > 0)
        {
            SlmRepairs.Hit("calls read from the text (<tool_call> tags)");
            return [.. tagged.Select(ParseOne).OfType<SlmToolCall>()];
        }
        if (text.Contains("<function=", StringComparison.Ordinal))
        {
            SlmRepairs.Hit("calls read from the text (<function=...> form)");
            return [.. XmlFunction().Matches(text).Select(m => QwenXml(m.Value)).OfType<SlmToolCall>()];
        }
        text = text.Trim('`').Trim();
        if (text.StartsWith("json", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();
        if (!(text.StartsWith('{') || text.StartsWith('[')))
        {
            // 16 Dec 2026: "</tool_call>\n{"name": "click", ...}\n jdbcTemplate</tool_call>" (a garbled tag): a whole
            // {name, arguments} object in the text is a call. Calls written as name(key="...") in prose are not
            // read here: with no real call, they are the model thinking aloud ("press_keys(keys="ctrl+t") again").
            var objects = Hidden(text, withCallSyntax: false);
            if (objects.Count > 0) SlmRepairs.Hit("calls read from the text (JSON objects)");
            return objects;
        }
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
        if (QwenXml(json) is { } xml) return xml;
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
            // 16 Dec 2026: what follows can be the next calls (After), when the model garbled </tool_call>.
            if (FirstObject(raw, out var after) is { } first)
            {
                SlmRepairs.Hit($"{name}: text after the arguments dropped");
                after = after.TrimStart().TrimStart('}').Trim();
                return new SlmToolCall(name, first, first.ToJsonString()) { After = after.Length > 0 ? after : null };
            }
            return new SlmToolCall(name, null, raw);
        }
    }

    /// <summary>The JSON object <paramref name="raw"/> starts with, whatever follows it; null if it does not start with a whole one.</summary>
    internal static JsonObject? FirstObject(string raw) => FirstObject(raw, out _);

    /// <summary>The JSON object <paramref name="raw"/> starts with, and the text after it.</summary>
    internal static JsonObject? FirstObject(string raw, out string after)
    {
        after = "";
        var text = raw.TrimStart();
        if (!text.StartsWith('{')) return null;
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true });
            var node = JsonNode.Parse(ref reader) as JsonObject;
            after = System.Text.Encoding.UTF8.GetString(bytes, (int)reader.BytesConsumed, bytes.Length - (int)reader.BytesConsumed);
            return node;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 16 Dec 2026 (SLM measure, scripts/test-slm.ps1 -Repeat): where &lt;/tool_call&gt; should end a call, Qwen3-4B int4
    /// often writes a stray token ("olley", " latter", "ッシュ"), so the server's parser puts the next calls in the
    /// first call's arguments: {"keys": "alt+left"}} latter, press_keys(keys="f5"). Those calls come after the one
    /// they were in. One the model also made properly later, or the call it was in, is not added again
    /// ("open_app(chrome) latter, press_keys(keys="ctrl+t") to open a" and then press_keys(ctrl+t)).
    /// </summary>
    public static IReadOnlyList<SlmToolCall> WithHidden(IReadOnlyList<SlmToolCall> calls)
    {
        if (calls.All(c => string.IsNullOrWhiteSpace(c.After))) return calls;
        var result = new List<SlmToolCall>();
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            result.Add(call);
            if (string.IsNullOrWhiteSpace(call.After)) continue;
            foreach (var hidden in Hidden(call.After, withCallSyntax: true))
            {
                if (Same(hidden, call) || calls.Skip(i + 1).Any(later => Same(hidden, later)) || result.Any(r => Same(hidden, r))) continue;
                SlmRepairs.Hit("call read from the text after a call's arguments");
                result.Add(hidden);
            }
        }
        return result;
    }

    /// <summary>
    /// The calls written in <paramref name="text"/>, in order: whole {"name": ..., "arguments": {...}} objects, and with
    /// <paramref name="withCallSyntax"/> calls written as the prompt's examples are, name(key="value", key2=3).
    /// </summary>
    internal static IReadOnlyList<SlmToolCall> Hidden(string text, bool withCallSyntax)
    {
        var found = new List<(int At, SlmToolCall Call)>();
        var taken = new List<(int Start, int End)>();
        foreach (Match m in NameKey().Matches(text))
        {
            var start = text.LastIndexOf('{', m.Index);
            if (start < 0 || taken.Any(t => start < t.End)) continue;
            if (FirstObject(text[start..], out var after) is { } obj && FromObject(obj) is { } call && call.Name.Length > 0)
            {
                found.Add((start, call));
                taken.Add((start, text.Length - after.Length));
            }
        }
        if (withCallSyntax)
        {
            foreach (Match m in CallSyntax().Matches(text))
            {
                if (taken.Any(t => m.Index >= t.Start && m.Index < t.End)) continue;
                var args = new JsonObject();
                foreach (Match pair in CallArgument().Matches(m.Groups[2].Value))
                {
                    var key = pair.Groups[1].Value;
                    if (pair.Groups[2].Success) args[key] = pair.Groups[2].Value;
                    else if (pair.Groups[3].Success) args[key] = pair.Groups[3].Value;
                    else
                    {
                        var bare = pair.Groups[4].Value;
                        args[key] = bare is "true" or "false" ? JsonValue.Create(bare == "true")
                            : int.TryParse(bare, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var n) ? JsonValue.Create(n)
                            : JsonValue.Create(bare);
                    }
                }
                found.Add((m.Index, new SlmToolCall(m.Groups[1].Value, args, args.ToJsonString())));
            }
        }
        return [.. found.OrderBy(f => f.At).Select(f => f.Call)];
    }

    /// <summary>The same function with the same arguments.</summary>
    private static bool Same(SlmToolCall a, SlmToolCall b) =>
        a.Name == b.Name && a.Arguments is not null && b.Arguments is not null && JsonNode.DeepEquals(a.Arguments, b.Arguments);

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

    /// <summary>
    /// Vision, Week 2 (17 Dec 2026): Qwen3.5 writes calls in the Qwen3-Coder form,
    /// &lt;function=name&gt;&lt;parameter=key&gt;value&lt;/parameter&gt;&lt;/function&gt;, when the
    /// server's parser leaves them in the text. Values that read as JSON numbers or booleans are kept
    /// as such. Null when the text is not in that form.
    /// </summary>
    public static SlmToolCall? QwenXml(string text)
    {
        var fn = XmlFunction().Match(text);
        if (!fn.Success) return null;
        var args = new JsonObject();
        foreach (Match p in XmlParameter().Matches(fn.Groups[2].Value))
        {
            var value = p.Groups[2].Value.Trim();
            JsonNode? node;
            if (long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var i)) node = JsonValue.Create(i);
            else if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) node = JsonValue.Create(d);
            else if (value is "true" or "false") node = JsonValue.Create(value == "true");
            else node = JsonValue.Create(value);
            args[p.Groups[1].Value.Trim()] = node;
        }
        return new SlmToolCall(fn.Groups[1].Value.Trim(), args, args.ToJsonString());
    }

    [GeneratedRegex(@"<function=([^>\s]+)>(.*?)(</function>|$)", RegexOptions.Singleline)]
    private static partial Regex XmlFunction();

    [GeneratedRegex(@"<parameter=([^>\s]+)>(.*?)</parameter>", RegexOptions.Singleline)]
    private static partial Regex XmlParameter();

    [GeneratedRegex(@"<think>.*?(</think>|$)", RegexOptions.Singleline)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"<tool_call>\s*(.*?)\s*</tool_call>", RegexOptions.Singleline)]
    private static partial Regex ToolCallTag();

    /// <summary>"name" as a key: where a {name, arguments} object may start.</summary>
    [GeneratedRegex(@"\{\s*""name""\s*:")]
    private static partial Regex NameKey();

    /// <summary>press_keys(keys="f5"), system_set(property="volume", value=20): only key=value arguments, so prose in brackets is not a call.</summary>
    [GeneratedRegex(@"\b([a-z][a-z_]*)\(\s*((?:[a-z_]+\s*=\s*(?:""[^""]*""|'[^']*'|[-+\w.]+)\s*,?\s*)+)\)")]
    private static partial Regex CallSyntax();

    [GeneratedRegex(@"([a-z_]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([-+\w.]+))")]
    private static partial Regex CallArgument();
}
