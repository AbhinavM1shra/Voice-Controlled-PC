using System.Text.Json;
using System.Text.Json.Nodes;

namespace Assistant.Contracts.Examples;

/// <summary>One worked example (A-F) from examples.json, with the messages pulled out by type.</summary>
public sealed record ExampleCase(
    string Id,
    string Title,
    ScreenSnapshot? Snapshot,
    SpeechResult? Speech,
    SpeechNoSpeech? NoSpeech,
    JsonObject? ExpectedDecision,
    JsonObject? ExpectedIntent,
    IReadOnlyList<JsonObject> AllMessages)
{
    public override string ToString() => $"{Id}: {Title}";
}

/// <summary>Loads examples.json (contract version 1).</summary>
public static class ExampleFile
{
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "contract", "examples.json");

    public static IReadOnlyList<ExampleCase> Load(string? path = null)
    {
        path ??= DefaultPath;
        var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
            ?? throw new JsonException($"{path} is empty.");
        var version = root["contract_version"]?.GetValue<int>();
        if (version != ContractVersion.Current)
        {
            throw new JsonException($"{path} is contract version {version}; this code speaks {ContractVersion.Current}.");
        }

        var cases = new List<ExampleCase>();
        foreach (var exampleNode in root["examples"]?.AsArray() ?? [])
        {
            var example = exampleNode!.AsObject();
            var all = new List<JsonObject>();
            ScreenSnapshot? snapshot = null;
            if (example["screen_snapshot"] is JsonObject snapshotNode)
            {
                all.Add(snapshotNode);
                snapshot = ContractJson.Deserialize<ScreenSnapshot>(snapshotNode);
            }

            SpeechResult? speech = null;
            SpeechNoSpeech? noSpeech = null;
            JsonObject? decision = null;
            JsonObject? intent = null;
            foreach (var step in example["steps"]?.AsArray() ?? [])
            {
                var message = step!["message"]!.AsObject();
                all.Add(message);
                switch (message["type"]!.GetValue<string>())
                {
                    case "speech.final": speech = ContractJson.Deserialize<SpeechResult>(message); break;
                    case "speech.no_speech": noSpeech = ContractJson.Deserialize<SpeechNoSpeech>(message); break;
                    case "mode.decision": decision = message; break;
                    case "intent": intent = message; break;
                }
            }

            cases.Add(new ExampleCase(
                example["id"]!.GetValue<string>(),
                example["title"]!.GetValue<string>(),
                snapshot, speech, noSpeech, decision, intent, all));
        }
        return cases;
    }
}
