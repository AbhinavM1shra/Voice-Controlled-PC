using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The worked examples, loaded from contract/examples.json (not retyped). Given each
/// example's speech.final and screen.snapshot, the pipeline must produce its mode.decision
/// and intent exactly. t_ms values come from the shared app clock and intent_id from a
/// running counter, so the test supplies the example's own readings for those.
/// </summary>
public class ExampleTests
{
    private static readonly IReadOnlyList<ExampleCase> Examples = ExampleFile.Load();

    public static TheoryData<string> SpeechExamples => ["A", "B", "C", "D", "E"];

    [Theory]
    [MemberData(nameof(SpeechExamples))]
    public void Mode_decision_matches_example(string id)
    {
        var example = Examples.Single(e => e.Id == id);
        var (decision, _) = Replay(example);
        AssertSame(example.ExpectedDecision, decision);
    }

    [Theory]
    [MemberData(nameof(SpeechExamples))]
    public void Intent_matches_example(string id)
    {
        var example = Examples.Single(e => e.Id == id);
        var (_, intent) = Replay(example);
        Assert.NotNull(intent);
        AssertSame(example.ExpectedIntent, intent);
    }

    [Theory]
    [MemberData(nameof(SpeechExamples))]
    public async Task Examples_are_unchanged_with_the_slm_on(string id)
    {
        // Block 6b must not touch any path the grammar handles: the SLM is never asked.
        var example = Examples.Single(e => e.Id == id);
        var readings = new[] { example.ExpectedDecision, example.ExpectedIntent }
            .OfType<JsonObject>().Select(n => n["t_ms"]!.GetValue<long>()).ToArray();
        var assist = FakeAssist.Always(FakeAssist.NotACommand());
        var pipeline = new UnderstandPipeline(Run.Data, new ScriptedClock(readings),
            new Sequence(example.ExpectedIntent?["intent_id"]?.GetValue<int>() ?? 1), assist: assist);

        var results = await pipeline.ProcessAllAsync(example.Speech!, example.Snapshot!);

        Assert.Empty(assist.Calls);
        var (decision, intent) = Assert.Single(results);
        AssertSame(example.ExpectedDecision, decision);
        AssertSame(example.ExpectedIntent, intent!);
    }

    [Fact]
    public void Example_F_no_speech_is_ignored()
    {
        var example = Examples.Single(e => e.Id == "F");
        var speech = new Harness.FakeSpeechSource(new ScriptedClock(0));
        var screen = new Harness.FakeScreenModel(new ScriptedClock(0));
        using var service = new UnderstandService(speech, screen, new UnderstandPipeline(Run.Data, new ScriptedClock(0)));
        var results = 0;
        service.OnResult += (_, _) => results++;

        Assert.NotNull(example.NoSpeech);
        ContractSchema.AssertValid(example.NoSpeech);
        Assert.Null(service.Handle(example.NoSpeech));
        Assert.Equal(0, results);
    }

    private static (ModeDecision, Intent?) Replay(ExampleCase example)
    {
        var readings = new[] { example.ExpectedDecision, example.ExpectedIntent }
            .OfType<JsonObject>().Select(n => n["t_ms"]!.GetValue<long>()).ToArray();
        var firstIntentId = example.ExpectedIntent?["intent_id"]?.GetValue<int>() ?? 1;
        var pipeline = new UnderstandPipeline(Run.Data, new ScriptedClock(readings), new Sequence(firstIntentId));

        ContractSchema.AssertValid(example.Speech!);
        ContractSchema.AssertValid(example.Snapshot!);
        var (decision, intent) = pipeline.Process(example.Speech!, example.Snapshot!);
        ContractSchema.AssertValid(decision);
        if (intent is not null) ContractSchema.AssertValid(intent);
        return (decision, intent);
    }

    private static void AssertSame(JsonObject? expected, IContractMessage actual)
    {
        var diffs = JsonDiff.Compare(expected, actual);
        Assert.True(diffs.Count == 0,
            $"{actual.Type} differs from examples.json:\n  {string.Join("\n  ", diffs)}\nactual:\n{ContractJson.Serialize(actual, indented: true)}");
    }
}
