using System.Text.Json.Nodes;
using Assistant.Contracts;
using Json.Schema;

namespace Assistant.Vision.Tests;

/// <summary>contract.schema.json, for the intents and log lines the vision lane makes.</summary>
internal static class Schema
{
    private static readonly Lazy<JsonSchema> Root = new(() => JsonSchema.FromFile(Path.Combine(AppContext.BaseDirectory, "contract", "contract.schema.json")));
    private static readonly Lock Gate = new();

    public static void AssertValid(IContractMessage message)
    {
        var node = ContractJson.ToNode(message);
        EvaluationResults results;
        lock (Gate) results = Root.Value.Evaluate(node, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (results.IsValid) return;
        var errors = results.Details.Where(d => d.HasErrors).SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"));
        Assert.Fail($"Not valid against contract.schema.json:\n{node.ToJsonString()}\n  " + string.Join("\n  ", errors));
    }
}
