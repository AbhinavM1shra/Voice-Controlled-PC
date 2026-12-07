using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;
using Assistant.Contracts.Examples;

namespace Assistant.Act.Tests;

/// <summary>The action.result addition: schema, records and contract/action-result-examples.json agree.</summary>
public class ActionResultContractTests
{
    private static readonly string[] Ids =
    [
        "done", "already", "failed_target_gone", "blocked_elevated_window",
        "blocked_focus_changed", "needs_confirm", "done_type_text_sensitive",
    ];

    public static TheoryData<string> ExampleIds => new(Ids);

    [Fact]
    public void Examples_file_has_the_seven_examples()
    {
        Assert.Equal(Ids, ActionResultExamples.Load().Select(e => e.Id));
    }

    [Theory]
    [MemberData(nameof(ExampleIds))]
    public void Example_matches_the_schema(string id)
    {
        ContractSchema.AssertValid(ActionResultExamples.Get(id).Result);
    }

    [Theory]
    [MemberData(nameof(ExampleIds))]
    public void Example_round_trips_through_the_record_unchanged(string id)
    {
        var original = ActionResultExamples.Get(id).Result;
        var record = ContractJson.Deserialize(original);
        Assert.IsType<ActionResult>(record);
        Assert.Empty(JsonDiff.Compare(original, record));
    }

    [Theory]
    [MemberData(nameof(ExampleIds))]
    public void Example_uses_known_error_codes_and_say_keys(string id)
    {
        var result = ContractJson.Deserialize<ActionResult>(ActionResultExamples.Get(id).Result);
        if (result.Error is { } error) Assert.Contains(error, ActionErrors.All);
        if (result.Say is { } say) Assert.Contains(say.Key, AllSayKeys());
    }

    [Fact]
    public void Sensitive_example_carries_no_text()
    {
        var result = ContractJson.Deserialize<ActionResult>(ActionResultExamples.Get("done_type_text_sensitive").Result);
        Assert.True(result.Sensitive);
        Assert.Equal(SayKeys.TypedPassword, result.Say!.Key);
        Assert.False(result.Say.Args.ContainsKey("text"));
    }

    [Fact]
    public void Status_values_are_exactly_the_schema_choices()
    {
        Assert.Equal(ContractSchema.Choices(ContractSchema.ActionResultDef["properties"]!["status"]!), WireNames<ActionStatus>());
    }

    [Fact]
    public void Method_values_are_exactly_the_schema_choices()
    {
        Assert.Equal(ContractSchema.Choices(ContractSchema.ActionResultDef["properties"]!["method"]!), WireNames<ExecMethod>());
    }

    [Fact]
    public void Action_and_undo_action_are_exactly_the_intent_actions()
    {
        var props = ContractSchema.ActionResultDef["properties"]!;
        var intentActions = ContractSchema.Choices(ContractSchema.SchemaDocument["$defs"]!["intent"]!["properties"]!["action"]!);
        Assert.Equal(intentActions, ContractSchema.Choices(props["action"]!));
        Assert.Equal(intentActions, ContractSchema.Choices(props["undo"]!["properties"]!["action"]!));
        Assert.Equal(intentActions, WireNames<IntentAction>());
    }

    [Fact]
    public void Target_is_the_same_shape_as_the_intent_target()
    {
        var intentTarget = ContractSchema.SchemaDocument["$defs"]!["intent"]!["properties"]!["target"]!;
        var resultTarget = ContractSchema.ActionResultDef["properties"]!["target"]!.DeepClone().AsObject();
        resultTarget.Remove("description");
        Assert.Empty(JsonDiff.Compare(intentTarget, resultTarget));
    }

    [Fact]
    public void Message_type_is_spelled_action_result()
    {
        Assert.Equal("action.result", ContractEnum.ToWire(MessageType.ActionResult));
        Assert.Equal("needs_confirm", ContractEnum.ToWire(ActionStatus.NeedsConfirm));
        Assert.Equal("not_supported", ContractEnum.ToWire(ActionStatus.NotSupported));
        Assert.Equal("ui_automation", ContractEnum.ToWire(ExecMethod.UiAutomation));
        Assert.Equal(typeof(ActionResult), ContractJson.ClrType(MessageType.ActionResult));
    }

    [Fact]
    public void Error_codes_list_every_constant_once()
    {
        var constants = ConstValues(typeof(ActionErrors));
        Assert.Equal(constants.Order(), ActionErrors.All.Order());
        Assert.Equal(ActionErrors.All.Count, ActionErrors.All.Distinct().Count());
        Assert.All(ActionErrors.All, code => Assert.Matches("^[a-z_]+$", code));
    }

    [Fact]
    public void Say_keys_are_unique_lowercase_keys()
    {
        var keys = AllSayKeys();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(keys, key => Assert.Matches(@"^[a-z_]+(\.[a-z_]+)?$", key));
    }

    [Fact]
    public void Schema_rejects_a_left_out_null()
    {
        var result = ActionResultExamples.Get("done").Result.DeepClone().AsObject();
        result.Remove("error");
        Assert.NotEmpty(ContractSchema.Errors(result));
    }

    [Fact]
    public void Schema_rejects_an_unknown_status_and_extra_keys()
    {
        var badStatus = ActionResultExamples.Get("done").Result.DeepClone().AsObject();
        badStatus["status"] = "exploded";
        Assert.NotEmpty(ContractSchema.Errors(badStatus));

        var extraKey = ActionResultExamples.Get("done").Result.DeepClone().AsObject();
        extraKey["text"] = "secret";
        Assert.NotEmpty(ContractSchema.Errors(extraKey));
    }

    [Fact]
    public void Deserialising_rejects_a_missing_required_field()
    {
        var result = ActionResultExamples.Get("done").Result.DeepClone().AsObject();
        result.Remove("sensitive");
        Assert.ThrowsAny<JsonException>(() => ContractJson.Deserialize(result));
    }

    private static List<string> WireNames<T>() where T : struct, Enum =>
        Enum.GetValues<T>().Select(ContractEnum.ToWire).ToList();

    internal static IReadOnlyList<string> AllSayKeys() => ConstValues(typeof(SayKeys));

    private static List<string> ConstValues(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
}
