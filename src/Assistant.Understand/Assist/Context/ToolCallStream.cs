using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Assistant.Understand.Assist.Context;

/// <summary>
/// Phase 3 (10 Dec 2026): an OpenAI-style streamed chat completion, read one "data:" line at a
/// time. Tool calls arrive as deltas (a name, then pieces of the arguments) under an index; a call
/// is complete when the next index starts or the stream finishes. OVMS 2026.5 with the hermes3
/// parser streams them this way (checked 10 Dec).
/// </summary>
public sealed class ToolCallStream
{
    private readonly List<(string Name, StringBuilder Args)> _calls = [];
    private readonly StringBuilder _content = new();
    private int _completed;

    /// <summary>The calls complete so far, in order.</summary>
    public List<SlmToolCall> Completed { get; } = [];

    public string Content => _content.ToString();

    public bool Finished { get; private set; }

    /// <summary>A finish_reason came: every call is complete, only the usage and [DONE] may follow.</summary>
    public bool Ended { get; private set; }

    public int? PromptTokens { get; private set; }

    /// <summary>How many of <see cref="PromptTokens"/> the server's prompt cache already held, when it says.</summary>
    public int? CachedTokens { get; private set; }

    /// <summary>
    /// 16 Dec 2026: OVMS ends a stream it cannot parse with data: {"error": {"message": "Generated tool call structure is
    /// not valid"}}. The call it was in the middle of is left out; the ones before it stand.
    /// </summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Reads one line of the stream. Returns the calls that this line completed (usually none or
    /// one; at the end, the last).
    /// </summary>
    public IReadOnlyList<SlmToolCall> Feed(string line)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return [];
        var data = line[5..].Trim();
        if (data == "[DONE]") return Finish();
        JsonObject? chunk;
        try
        {
            chunk = JsonNode.Parse(data) as JsonObject;
        }
        catch (JsonException)
        {
            return [];
        }
        if (chunk?["usage"]?["prompt_tokens"] is JsonValue pt && pt.TryGetValue<int>(out var p)) PromptTokens = p;
        CachedTokens = OpenAiCompatibleAssist.CachedTokens(chunk) ?? CachedTokens;
        if (chunk?["error"] is { } error)
        {
            Error = error["message"] is JsonValue m && m.TryGetValue<string>(out var message) ? message : error.ToJsonString();
            return [];
        }
        // The last chunk (usage) has "choices": [].
        var choice = chunk?["choices"] is JsonArray { Count: > 0 } choices ? choices[0] : null;
        var delta = choice?["delta"];
        if (delta?["content"] is JsonValue c && c.TryGetValue<string>(out var text)) _content.Append(text);
        if (delta?["tool_calls"] is JsonArray calls)
        {
            foreach (var call in calls)
            {
                var index = call?["index"] is JsonValue iv && iv.TryGetValue<int>(out var i) ? i : _calls.Count == 0 ? 0 : _calls.Count - 1;
                while (_calls.Count <= index) _calls.Add(("", new StringBuilder()));
                if (call?["function"]?["name"] is JsonValue nv && nv.TryGetValue<string>(out var name) && name.Length > 0) _calls[index] = (name, _calls[index].Args);
                if (call?["function"]?["arguments"] is JsonValue av && av.TryGetValue<string>(out var args)) _calls[index].Args.Append(args);
            }
        }
        var done = new List<SlmToolCall>();
        // Every call before the last one started is complete.
        while (_completed < _calls.Count - 1) done.Add(Complete(_completed++));
        // finish_reason: every call is complete (the usage chunk and [DONE] still follow).
        if (choice?["finish_reason"] is JsonValue f && f.TryGetValue<string>(out var reason) && reason.Length > 0)
        {
            Ended = true;
            while (_completed < _calls.Count) done.Add(Complete(_completed++));
        }
        return done;
    }

    /// <summary>The end of the stream: the last call is complete.</summary>
    public IReadOnlyList<SlmToolCall> Finish()
    {
        if (Finished) return [];
        Finished = true;
        var done = new List<SlmToolCall>();
        // After an error, the last call started is the one the server could not parse.
        var whole = Error is null ? _calls.Count : _calls.Count - 1;
        while (_completed < whole) done.Add(Complete(_completed++));
        return done;
    }

    private SlmToolCall Complete(int index)
    {
        var (name, args) = _calls[index];
        var call = SlmTools.Call(name, JsonValue.Create(args.Length == 0 ? "{}" : args.ToString()));
        Completed.Add(call);
        return call;
    }
}
