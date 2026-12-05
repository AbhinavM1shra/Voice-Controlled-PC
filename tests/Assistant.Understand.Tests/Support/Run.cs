using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;

namespace Assistant.Understand.Tests.Support;

/// <summary>
/// A pipeline on fake inputs. Every message it produces is checked against
/// contract.schema.json before the test sees it.
/// </summary>
public sealed class Run
{
    public static readonly UnderstandData Data = UnderstandData.Load();

    private readonly FakeSpeechSource _speech = new(new ScriptedClock(10_000), firstUtteranceId: 1);

    public Run(FakeApp app = FakeApp.Outlook, ListState list = ListState.None)
    {
        Screen = new FakeScreenModel(new ScriptedClock(9_000), app);
        if (list != ListState.None) Screen.SetListState(list);
        Pipeline = new UnderstandPipeline(Data, new ScriptedClock(10_000));
    }

    public FakeScreenModel Screen { get; }

    public UnderstandPipeline Pipeline { get; }

    /// <summary>Say a line in FakeSpeechSource syntax: "text | conf | flags".</summary>
    public (ModeDecision Decision, Intent? Intent) Say(string line) => Process(_speech.Parse(line), Screen.Current);

    public (ModeDecision Decision, Intent? Intent) Process(SpeechResult speech, ScreenSnapshot screen)
    {
        ContractSchema.AssertValid(speech);
        ContractSchema.AssertValid(screen);
        var (decision, intent) = Pipeline.Process(speech, screen);
        ContractSchema.AssertValid(decision);
        if (intent is not null) ContractSchema.AssertValid(intent);
        return (decision, intent);
    }

    /// <summary>Like <see cref="Say"/>, through ProcessAll: one result per part of a split utterance.</summary>
    public IReadOnlyList<(ModeDecision Decision, Intent? Intent)> SayAll(string line)
    {
        var speech = _speech.Parse(line);
        ContractSchema.AssertValid(speech);
        ContractSchema.AssertValid(Screen.Current);
        var results = Pipeline.ProcessAll(speech, Screen.Current);
        foreach (var (decision, intent) in results)
        {
            ContractSchema.AssertValid(decision);
            if (intent is not null) ContractSchema.AssertValid(intent);
        }
        return results.Select(r => (r.decision, r.intent)).ToList();
    }
}
