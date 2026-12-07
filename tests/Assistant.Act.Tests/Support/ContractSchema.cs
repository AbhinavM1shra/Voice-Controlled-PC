using System.Text.Json.Nodes;
using Assistant.Contracts;
using Json.Schema;

namespace Assistant.Act.Tests.Support;

/// <summary>Validates messages against contract.schema.json (same check as Assistant.Understand.Tests).</summary>
public static class ContractSchema
{
    public static string SchemaPath => Path.Combine(AppContext.BaseDirectory, "contract", "contract.schema.json");

    private static readonly Lazy<JsonSchema> Root = new(() => JsonSchema.FromFile(SchemaPath));
    private static readonly Lock Gate = new();

    public static JsonNode SchemaDocument => JsonNode.Parse(File.ReadAllText(SchemaPath))!;

    /// <summary>The action.result definition.</summary>
    public static JsonNode ActionResultDef => SchemaDocument["$defs"]!["action.result"]!;

    public static IReadOnlyList<string> Errors(JsonNode message)
    {
        EvaluationResults results;
        lock (Gate)
        {
            results = Root.Value.Evaluate(message, new EvaluationOptions { OutputFormat = OutputFormat.List });
        }
        if (results.IsValid) return [];
        return results.Details
            .Where(d => d.HasErrors)
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation} ({d.EvaluationPath}): {e.Value}"))
            .DefaultIfEmpty("invalid (no detail)")
            .ToList();
    }

    public static void AssertValid(JsonNode message)
    {
        var errors = Errors(message);
        if (errors.Count > 0)
        {
            Assert.Fail($"Message does not match contract.schema.json:\n{message.ToJsonString()}\n  " + string.Join("\n  ", errors));
        }
    }

    public static void AssertValid(IContractMessage message) => AssertValid(ContractJson.ToNode(message));

    public static List<string> Choices(JsonNode enumOwner) =>
        enumOwner["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
}
