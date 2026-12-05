using System.Text.Json;
using System.Text.Json.Nodes;

namespace Assistant.Contracts.Examples;

/// <summary>
/// Structural JSON comparison: key order is ignored and numbers compare by value
/// (1 equals 1.0). Returns one line per difference, with its JSON path.
/// </summary>
public static class JsonDiff
{
    public static IReadOnlyList<string> Compare(JsonNode? expected, JsonNode? actual)
    {
        var diffs = new List<string>();
        Walk(Reparse(expected), Reparse(actual), "$", diffs);
        return diffs;
    }

    public static IReadOnlyList<string> Compare(JsonNode? expected, IContractMessage actual) =>
        Compare(expected, ContractJson.ToNode(actual));

    // Re-parsing gives JsonElement-backed values, so every leaf compares the same way.
    private static JsonNode? Reparse(JsonNode? node) => node is null ? null : JsonNode.Parse(node.ToJsonString());

    private static void Walk(JsonNode? expected, JsonNode? actual, string path, List<string> diffs)
    {
        switch (expected, actual)
        {
            case (null, null):
                return;
            case (null, _):
                diffs.Add($"{path}: expected null, got {actual!.ToJsonString()}");
                return;
            case (_, null):
                diffs.Add($"{path}: expected {expected.ToJsonString()}, got null");
                return;
            case (JsonObject e, JsonObject a):
                foreach (var (key, value) in e)
                {
                    if (!a.ContainsKey(key)) diffs.Add($"{path}.{key}: missing (expected {value?.ToJsonString() ?? "null"})");
                    else Walk(value, a[key], $"{path}.{key}", diffs);
                }
                foreach (var (key, value) in a)
                {
                    if (!e.ContainsKey(key)) diffs.Add($"{path}.{key}: unexpected key (got {value?.ToJsonString() ?? "null"})");
                }
                return;
            case (JsonArray e, JsonArray a):
                if (e.Count != a.Count) diffs.Add($"{path}: expected {e.Count} items, got {a.Count}");
                for (var i = 0; i < Math.Min(e.Count, a.Count); i++) Walk(e[i], a[i], $"{path}[{i}]", diffs);
                return;
            case (JsonValue e, JsonValue a):
                if (!LeafEquals(e.GetValue<JsonElement>(), a.GetValue<JsonElement>()))
                {
                    diffs.Add($"{path}: expected {e.ToJsonString()}, got {a.ToJsonString()}");
                }
                return;
            default:
                diffs.Add($"{path}: expected {expected.ToJsonString()}, got {actual.ToJsonString()}");
                return;
        }
    }

    private static bool LeafEquals(JsonElement e, JsonElement a)
    {
        if (e.ValueKind != a.ValueKind) return false;
        return e.ValueKind switch
        {
            JsonValueKind.Number => Math.Abs(e.GetDouble() - a.GetDouble()) < 1e-9,
            JsonValueKind.String => e.GetString() == a.GetString(),
            _ => true, // true, false, null: same kind is equal
        };
    }
}
