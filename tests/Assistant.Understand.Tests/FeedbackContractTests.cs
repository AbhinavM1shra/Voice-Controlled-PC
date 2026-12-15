using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Feedback experiment 1 (15 Dec 2026): the three feedback.* messages and contract.schema.json agree.</summary>
public class FeedbackContractTests
{
    private static FeedbackSession Session(FeedbackEvent what) => new()
    {
        TMs = 10, Session = "20261215-101500-ab12", Event = what, Time = "2026-12-15T10:15:00.000+05:30",
        RedBelow = 0.30, YellowBelow = 0.60, RecentUtterances = 5, MarkHotkey = "Ctrl+Alt+W",
    };

    internal static FeedbackUtterance Utterance(IReadOnlyList<FeedbackTypedWord>? typed) => new()
    {
        TMs = 2500, Session = "20261215-101500-ab12", UtteranceId = 3, IntentId = 4,
        App = new FeedbackApp("notepad", "Notepad"), EndReason = EndReason.KeyReleased, Confidence = 0.4,
        Heard = [new("um", 0.5, false), new("twenty", 0.9, false), new("three", 0.4, true)],
        TypedText = "23.",
        Typed = typed,
        Dropped = [new("um", RemovalKind.Filler, [0])],
        BoostedText = "um twenty three", UnboostedText = "um twenty tree", UnboostedMs = 120, Status = ActionStatus.Done,
    };

    private static FeedbackAction Action() => new()
    {
        TMs = 9000, Session = "20261215-101500-ab12", UtteranceId = 3, IntentId = 4, WordIndex = 0, Action = FeedbackActionKind.Replaced,
        Before = "23", After = "33", Doubt = Doubt.Yellow, Conf = 0.4, MsSinceTyped = 6500, How = FeedbackHow.Edit,
    };

    public static TheoryData<string> Names => new() { "session start", "session end", "utterance", "utterance without a map", "utterance would drop", "action" };

    private static IContractMessage Message(string name) => name switch
    {
        "session start" => Session(FeedbackEvent.Start),
        "session end" => Session(FeedbackEvent.End),
        "utterance" => Utterance([new("23", [1, 2], 0.4, Doubt.Yellow, true), new(".", [], null, Doubt.None, false)]),
        "utterance without a map" => Utterance(null),
        "utterance would drop" => Utterance(null) with { WouldDrop = true, WouldDropReason = WouldDropReason.Unsure },
        "action" => Action(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_message_matches_the_schema(string name) => ContractSchema.AssertValid(Message(name));

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_message_round_trips_through_the_records_unchanged(string name)
    {
        var node = ContractJson.ToNode(Message(name));
        var back = ContractJson.ToNode(ContractJson.Deserialize(node));
        Assert.True(JsonNode.DeepEquals(node, back), $"{node.ToJsonString()}\n!=\n{back.ToJsonString()}");
    }

    [Fact]
    public void The_wire_names_are_the_ones_the_report_reads()
    {
        var json = ContractJson.Serialize(Message("utterance"));
        Assert.Contains("\"type\":\"feedback.utterance\"", json);
        Assert.Contains("\"is_last_word\":true", json);
        Assert.Contains("\"doubt\":\"yellow\"", json);
        Assert.Contains("\"typed_text\":\"23.\"", json);
        Assert.Contains("\"ms_since_typed\":6500", ContractJson.Serialize(Action()));
        Assert.Contains("\"action\":\"replaced\"", ContractJson.Serialize(Action()));
    }

    [Theory]
    [InlineData(typeof(FeedbackEvent), "feedback.session", "event")]
    [InlineData(typeof(Doubt), "feedback.action", "doubt")]
    [InlineData(typeof(FeedbackActionKind), "feedback.action", "action")]
    [InlineData(typeof(FeedbackHow), "feedback.action", "how")]
    [InlineData(typeof(ActionStatus), "feedback.utterance", "status")]
    [InlineData(typeof(EndReason), "feedback.utterance", "end_reason")]
    [InlineData(typeof(WouldDropReason), "feedback.utterance", "would_drop_reason")]
    public void Enum_values_are_exactly_the_schema_choices(Type enumType, string message, string property)
    {
        var choices = ContractSchema.SchemaDocument["$defs"]![message]!["properties"]![property]!["enum"]!
            .AsArray().Where(n => n is not null).Select(n => n!.GetValue<string>()).ToList();
        Assert.Equal(choices, WireNames(enumType));
    }

    [Fact]
    public void Nested_enums_match_the_schema_choices()
    {
        var utterance = ContractSchema.SchemaDocument["$defs"]!["feedback.utterance"]!["properties"]!;
        var doubt = utterance["typed"]!["items"]!["properties"]!["doubt"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>());
        var kinds = utterance["dropped"]!["items"]!["properties"]!["kind"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>());
        Assert.Equal(doubt, WireNames(typeof(Doubt)));
        Assert.Equal(kinds, WireNames(typeof(RemovalKind)));
    }

    [Fact]
    public void A_log_from_before_round_2_still_reads_and_validates()
    {
        // Round 2, step 2: would_drop and would_drop_reason are optional; an old line reads as not would-drop.
        var old = ContractJson.ToNode(Utterance(null));
        old.Remove("would_drop");
        old.Remove("would_drop_reason");
        Assert.Empty(ContractSchema.Errors(old));
        var read = (FeedbackUtterance)ContractJson.Deserialize(old.ToJsonString());
        Assert.Equal((false, (WouldDropReason?)null), (read.WouldDrop, read.WouldDropReason));
    }

    [Fact]
    public void Schema_rejects_an_unknown_would_drop_reason()
    {
        var utterance = ContractJson.ToNode(Utterance(null));
        utterance["would_drop_reason"] = "cough";
        Assert.NotEmpty(ContractSchema.Errors(utterance));
    }

    [Fact]
    public void Schema_rejects_an_unknown_doubt_level()
    {
        var action = ContractJson.ToNode(Action());
        action["doubt"] = "orange";
        Assert.NotEmpty(ContractSchema.Errors(action));
    }

    [Fact]
    public void Schema_rejects_a_left_out_null()
    {
        var utterance = ContractJson.ToNode(Utterance(null));
        utterance.Remove("typed");
        Assert.NotEmpty(ContractSchema.Errors(utterance));
    }

    private static List<string> WireNames(Type enumType) =>
        Enum.GetValues(enumType).Cast<Enum>()
            .Select(v => JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(v, enumType, ContractJson.Options))!)
            .ToList();
}
