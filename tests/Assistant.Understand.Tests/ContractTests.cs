using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

public class ContractTests
{
    private static IEnumerable<JsonObject> AllExampleMessages() =>
        ExampleFile.Load().SelectMany(e => e.AllMessages);

    [Fact]
    public void Every_example_message_matches_the_schema()
    {
        var failures = AllExampleMessages()
            .Select(m => (m, errors: ContractSchema.Errors(m)))
            .Where(x => x.errors.Count > 0)
            .Select(x => $"{x.m["type"]}: {string.Join("; ", x.errors)}")
            .ToList();
        Assert.Empty(failures);
    }

    [Fact]
    public void Every_example_message_round_trips_through_the_records_unchanged()
    {
        // Proves the C# records carry exactly the contract's fields: nothing dropped,
        // nothing added, nulls written, enums spelled the contract's way.
        var failures = new List<string>();
        foreach (var original in AllExampleMessages())
        {
            var record = ContractJson.Deserialize(original);
            var diffs = JsonDiff.Compare(original, record);
            failures.AddRange(diffs.Select(d => $"{original["type"]}: {d}"));
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void Examples_file_has_the_six_worked_examples()
    {
        Assert.Equal(["A", "B", "C", "D", "E", "F"], ExampleFile.Load().Select(e => e.Id));
    }

    [Theory]
    [InlineData(typeof(Activation), "speech.final", "activation")]
    [InlineData(typeof(EndReason), "speech.final", "end_reason")]
    [InlineData(typeof(Profile), "speech.final", "profile")]
    [InlineData(typeof(ListState), "screen.snapshot", "list_state")]
    [InlineData(typeof(Mode), "mode.decision", "mode")]
    [InlineData(typeof(DictationStyle), "mode.decision", "dictation_style")]
    [InlineData(typeof(IntentSource), "intent", "source")]
    [InlineData(typeof(IntentKind), "intent", "kind")]
    [InlineData(typeof(IntentAction), "intent", "action")]
    public void Enum_values_are_exactly_the_schema_choices(Type enumType, string message, string property)
    {
        var schemaChoices = ContractSchema.SchemaDocument["$defs"]![message]!["properties"]![property]!["enum"]!
            .AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Equal(schemaChoices, WireNames(enumType));
    }

    [Fact]
    public void Nested_enums_match_the_schema_choices()
    {
        var defs = ContractSchema.SchemaDocument["$defs"]!;
        var kinds = defs["screen.snapshot"]!["properties"]!["focused_field"]!["properties"]!["kind"]!["enum"]!;
        var patterns = defs["screen.snapshot"]!["properties"]!["controls"]!["items"]!["properties"]!["patterns"]!["items"]!["enum"]!;
        var types = defs.AsObject().Select(kv => kv.Key);

        Assert.Equal(kinds.AsArray().Select(n => n!.GetValue<string>()), WireNames(typeof(FieldKind)));
        Assert.Equal(patterns.AsArray().Select(n => n!.GetValue<string>()), WireNames(typeof(ControlPattern)));
        Assert.Equal(types, WireNames(typeof(MessageType)));
    }

    [Fact]
    public void Enums_use_the_contract_spelling()
    {
        Assert.Equal("push_to_talk", ContractEnum.ToWire(Activation.PushToTalk));
        Assert.Equal("speech.no_speech", ContractEnum.ToWire(MessageType.SpeechNoSpeech));
        Assert.Equal("captions_toggle", ContractEnum.ToWire(IntentAction.CaptionsToggle));
        Assert.Equal("rich_text", ContractEnum.ToWire(FieldKind.RichText));
        Assert.Equal("float32", ContractEnum.ToWire(AudioFormat.Float32));
        Assert.Equal("self_correction", ContractEnum.ToWire(RemovalKind.SelfCorrection));
        Assert.Equal(IntentAction.ListStart, ContractEnum.Parse<IntentAction>("list_start"));
    }

    [Fact]
    public void Schema_rejects_an_unknown_action()
    {
        var intent = ExampleFile.Load().Single(e => e.Id == "A").ExpectedIntent!.DeepClone().AsObject();
        intent["action"] = "explode";
        Assert.NotEmpty(ContractSchema.Errors(intent));
    }

    [Fact]
    public void Schema_rejects_a_left_out_null()
    {
        var end = JsonNode.Parse("""{"type":"utterance.end","v":1,"t_ms":1,"utterance_id":1,"reason":"key_released","audio_ms":10}""")!;
        Assert.NotEmpty(ContractSchema.Errors(end));
    }

    [Fact]
    public void Deserialising_rejects_unknown_keys()
    {
        const string json = """{"type":"speech.partial","v":1,"t_ms":1,"utterance_id":1,"text":"hi","extra":true}""";
        Assert.ThrowsAny<JsonException>(() => ContractJson.Deserialize(json));
    }

    [Fact]
    public void Deserialising_rejects_a_missing_required_field()
    {
        const string json = """{"type":"speech.partial","v":1,"t_ms":1,"text":"hi"}""";
        Assert.ThrowsAny<JsonException>(() => ContractJson.Deserialize(json));
    }

    private static List<string> WireNames(Type enumType) =>
        Enum.GetValues(enumType).Cast<Enum>()
            .Select(v => JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(v, enumType, ContractJson.Options))!)
            .ToList();
}
