using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Act.Tests.Support;

/// <summary>One example from contract/action-result-examples.json.</summary>
public sealed record ActionResultExample(string Id, string Title, JsonObject Result)
{
    public override string ToString() => Id;
}

/// <summary>Loads contract/action-result-examples.json.</summary>
public static class ActionResultExamples
{
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "contract", "action-result-examples.json");

    public static IReadOnlyList<ActionResultExample> Load()
    {
        var root = JsonNode.Parse(File.ReadAllText(DefaultPath))?.AsObject()
            ?? throw new JsonException($"{DefaultPath} is empty.");
        Assert.Equal(ContractVersion.Current, root["contract_version"]!.GetValue<int>());
        return root["examples"]!.AsArray()
            .Select(n => n!.AsObject())
            .Select(e => new ActionResultExample(
                e["id"]!.GetValue<string>(), e["title"]!.GetValue<string>(), e["result"]!.AsObject()))
            .ToList();
    }

    public static ActionResultExample Get(string id) => Load().Single(e => e.Id == id);
}
