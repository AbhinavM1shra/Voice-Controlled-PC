using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Vision lane (18 Dec 2026): the vision.* messages, the new intent sources, and contract.schema.json agree.</summary>
public class VisionContractTests
{
    private const string Run = "20261218-101500-ab12";

    private static VisionSession Session(VisionEvent what) => new()
    {
        TMs = 10, Session = Run, Event = what, Time = "2026-12-18T10:15:00.000+05:30", Flag = "face", Record = false,
        CameraOn = true, GesturesOn = true, PointerOn = true, DwellOn = false,
        Camera = what == VisionEvent.Start ? null : new VisionCamera("Integrated Camera", "shared", 640, 480, 30),
        Devices = new Dictionary<string, string> { ["face_detector"] = "NPU", ["face_landmarks"] = "GPU" },
        Settings = new JsonObject { ["hotkey"] = "Ctrl+Alt+X", ["deixis"] = new JsonObject { ["min_share"] = 0.6 } },
        ClockOffsetMs = what == VisionEvent.Start ? 0.0 : null,
        Why = what == VisionEvent.Change ? "voice: camera_off" : null,
    };

    private static VisionStats Stats() => new()
    {
        TMs = 5010, Session = Run, Fps = 27.4, Frames = 137, Dropped = 3,
        MsPerModel = new Dictionary<string, double> { ["face_landmarks"] = 4.2 }, CpuPercent = 6.5,
        FrameToCursorP50Ms = 31, FrameToCursorP95Ms = 48, StepDown = 0,
    };

    private static VisionGesture Gesture(bool fired) => new()
    {
        TMs = 9000, Session = Run, Gesture = "raise_eyebrows", Peak = 0.82, HeldMs = 420,
        Outcome = fired ? GestureOutcome.Fired : GestureOutcome.Suppressed,
        Reason = fired ? null : GestureSuppressed.Speaking, Action = "click", IntentId = fired ? 12 : null,
    };

    private static VisionDeixis Deixis(DeixisChoice choice) => new()
    {
        TMs = 12000, Session = Run, UtteranceId = 4, Word = choice == DeixisChoice.Point ? "here" : "this",
        WordStartMs = 11500, WordEndMs = 11700, FromMs = 11100, ToMs = 11700, Samples = 36,
        PointerSource = PointerSource.Mouse,
        Candidates = [new("Bold", "Button", 0.7), new("Italic", "Button", 0.3)],
        Choice = choice, ChoiceName = choice == DeixisChoice.Control ? "Bold" : null,
        Point = choice is DeixisChoice.Control or DeixisChoice.Point ? [400, 120] : null,
        Why = choice switch { DeixisChoice.Control => "majority", DeixisChoice.Ask => "no_majority", DeixisChoice.Point => "median", _ => "nothing_named" },
        IntentId = choice == DeixisChoice.Control ? 7 : null,
    };

    public static TheoryData<string> Names => new()
    {
        "session start", "session change", "session end", "stats", "gesture fired", "gesture suppressed",
        "deixis control", "deixis ask", "deixis point", "deixis none",
    };

    private static IContractMessage Message(string name) => name switch
    {
        "session start" => Session(VisionEvent.Start),
        "session change" => Session(VisionEvent.Change),
        "session end" => Session(VisionEvent.End),
        "stats" => Stats(),
        "gesture fired" => Gesture(true),
        "gesture suppressed" => Gesture(false),
        "deixis control" => Deixis(DeixisChoice.Control),
        "deixis ask" => Deixis(DeixisChoice.Ask),
        "deixis point" => Deixis(DeixisChoice.Point),
        "deixis none" => Deixis(DeixisChoice.None) with { PointerSource = null, Samples = 0, Candidates = [] },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_message_matches_the_schema(string name) => ContractSchema.AssertValid(ContractJson.ToNode(Message(name)));

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_message_round_trips_through_the_records_unchanged(string name)
    {
        var node = ContractJson.ToNode(Message(name));
        var back = ContractJson.ToNode(ContractJson.Deserialize(node));
        Assert.True(JsonNode.DeepEquals(node, back), $"{node.ToJsonString()}\n!=\n{back.ToJsonString()}");
    }

    [Theory]
    [InlineData(typeof(VisionEvent), "vision.session", "event")]
    [InlineData(typeof(GestureOutcome), "vision.gesture", "outcome")]
    [InlineData(typeof(DeixisChoice), "vision.deixis", "choice")]
    public void Enum_values_are_exactly_the_schema_choices(Type enumType, string message, string property)
    {
        var schema = ContractSchema.SchemaDocument["$defs"]![message]!["properties"]![property]!["enum"]!.AsArray()
            .Select(v => v!.GetValue<string>()).ToList();
        Assert.Equal(schema, WireNames(enumType));
    }

    [Fact]
    public void Suppression_reasons_and_pointer_sources_are_the_schema_choices_besides_null()
    {
        Assert.Equal(SchemaNonNull("vision.gesture", "reason"), WireNames(typeof(GestureSuppressed)));
        Assert.Equal(SchemaNonNull("vision.deixis", "pointer_source"), WireNames(typeof(PointerSource)));
    }

    [Fact]
    public void The_new_intent_sources_have_their_contract_spelling_and_validate()
    {
        Assert.Equal("speech+pointer", ContractEnum.ToWire(IntentSource.SpeechPointer));
        Assert.Equal("vision.gesture", ContractEnum.ToWire(IntentSource.VisionGesture));
        foreach (var source in new[] { IntentSource.SpeechPointer, IntentSource.VisionGesture })
        {
            var intent = new Intent
            {
                TMs = 100, IntentId = 3, UtteranceId = 2, SnapshotId = 5, Source = source, Kind = IntentKind.Command,
                Action = IntentAction.Invoke, Target = new IntentTarget("c4", "Bold", "Button", "Word"), Args = [],
                Confidence = 0.9, TStartMs = 90, TEndMs = 100,
            };
            ContractSchema.AssertValid(ContractJson.ToNode(intent));
        }
    }

    [Fact]
    public void Vision_messages_carry_no_image_or_embedding_fields()
    {
        // Privacy rule 5: numbers only. No property of any vision.* message may hold an image or a face embedding.
        foreach (var name in new[] { "vision.session", "vision.stats", "vision.gesture", "vision.deixis" })
        {
            var properties = ContractSchema.SchemaDocument["$defs"]![name]!["properties"]!.AsObject().Select(p => p.Key);
            Assert.DoesNotContain(properties, p => p.Contains("image") || p.Contains("frame_data") || p.Contains("embedding") || p.Contains("pixels"));
        }
    }

    [Fact]
    public async Task Gesture_phrases_put_on_the_excluded_list_never_reach_the_model()
    {
        var assist = FakeAssist.Picking("click Send");
        var run = new Run(assist: assist);
        run.Screen.SetFieldFocused(false);
        run.Pipeline.Escalation.ExcludedPhrases = new HashSet<string> { "camera off" };

        await run.SayAsync("camera off | 0.95");
        Assert.Empty(assist.Asks);

        // Without the list (no --gesture) the same words go to the model as before.
        var before = FakeAssist.Picking("click Send");
        var plain = new Run(assist: before);
        plain.Screen.SetFieldFocused(false);
        await plain.SayAsync("camera off | 0.95");
        Assert.NotEmpty(before.Asks);
    }

    private static List<string> SchemaNonNull(string message, string property) =>
        ContractSchema.SchemaDocument["$defs"]![message]!["properties"]![property]!["enum"]!.AsArray()
            .Where(v => v is not null).Select(v => v!.GetValue<string>()).ToList();

    private static List<string> WireNames(Type enumType) =>
        Enum.GetValues(enumType).Cast<Enum>()
            .Select(e => System.Text.Json.JsonSerializer.Deserialize<string>(System.Text.Json.JsonSerializer.Serialize(e, enumType, ContractJson.Options))!)
            .ToList();
}
