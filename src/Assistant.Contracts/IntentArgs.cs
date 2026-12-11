using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Assistant.Contracts;

// intent.args is a free-form object in the schema. These records are typed views of the
// shapes the worked examples use; Intent.Args stays a JsonObject on the wire.

/// <summary>One deletion made by the dictation engine.</summary>
public sealed record RemovedSpan
{
    public required string Text { get; init; }
    public required RemovalKind Kind { get; init; }
    /// <summary>[first, last] index into speech.final words, inclusive.</summary>
    public required IReadOnlyList<int> WordIndex { get; init; }
    /// <summary>Only where applicable (self-corrections); omitted otherwise, as in example B.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Conf { get; init; }
}

/// <summary>args of a dictation intent (action type_text).</summary>
public sealed record DictationArgs
{
    public required string Text { get; init; }
    public required string Verbatim { get; init; }
    public required IReadOnlyList<RemovedSpan> Removed { get; init; }
    public required IReadOnlyList<string> Highlight { get; init; }
    public required FieldKind Format { get; init; }
    /// <summary>12 Dec 2026: each rewrite the dictation formatter made; omitted when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FormattedSpan>? Formatted { get; init; }
}

/// <summary>One formatter rewrite: the rule, the words as said and what was typed instead.</summary>
public sealed record FormattedSpan
{
    public required string Rule { get; init; }
    public required string From { get; init; }
    public required string To { get; init; }
}

public sealed record ClarifyOption(string ControlId, string Name, double MatchScore);

/// <summary>args of a clarify intent (action ask_user).</summary>
public sealed record ClarifyArgs(string Question, IReadOnlyList<ClarifyOption> Options);

public static class IntentArgs
{
    public static JsonObject From<T>(T args) =>
        JsonSerializer.SerializeToNode(args, ContractJson.Options)?.AsObject()
        ?? throw new InvalidOperationException("Args serialised to null.");

    public static T Read<T>(JsonObject args) =>
        args.Deserialize<T>(ContractJson.Options)
        ?? throw new JsonException($"Args are not a {typeof(T).Name}.");
}
