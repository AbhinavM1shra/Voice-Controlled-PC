using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Config;

namespace Assistant.Understand.Tests.Support;

/// <summary>
/// A pipeline on fake inputs. Every message it produces is checked against
/// contract.schema.json before the test sees it.
/// </summary>
public sealed class Run
{
    private static readonly UnderstandData File = UnderstandData.Load();

    /// <summary>
    /// understand.yaml with the first planner (slm.planner: v1) and its goal check on: most planner tests are of its
    /// requests. The short planner the file turns on is tested in ShortPlannerTests. The mode follows focus here
    /// (routing.mode_follows_focus: true; false in understand.yaml since 21 Dec 2026): the routing tests are of
    /// dictation in a focused field. ModeByVoiceTests covers the shipped setting. A web search goes step by step here
    /// (act.one_step_search: false; true in understand.yaml since 28 Dec 2026): PlanStepsTests and SearchPageTests cover it in one step.
    /// </summary>
    public static readonly UnderstandData Data = File with
    {
        Config = File.Config with
        {
            Slm = File.Config.Slm with { Planner = PlannerVersion.V1, GoalAgent = true },
            AskPerOrder = false, // most of these are about what the model makes of a whole sentence
            Routing = File.Config.Routing with { ModeFollowsFocus = true },
            Act = File.Config.Act with { OneStepSearch = false },
        },
    };

    /// <summary>The same with the list of websites, which understand.yaml has and does not use (use_website_list): for the tests of what it does.</summary>
    public static readonly UnderstandData WithSites = Data with { Config = Data.Config with { UseWebsiteList = true, Act = File.Config.Act } };

    /// <summary>The same without the words that are only spelled like a command (thresholds.near_phrase_accept), for the tests of those that sound like one.</summary>
    public static UnderstandData OnlyBySound(UnderstandData data) => data with { Config = data.Config with { Thresholds = data.Config.Thresholds with { NearPhraseAccept = 0 } } };

    /// <summary>
    /// The planner on its own: the five goal switches off (on in understand.yaml since 19 Dec 2026), for
    /// tests of the plan, repair and queue without the goal check, the extra asks and the recipes.
    /// </summary>
    public static readonly UnderstandData PlannerOnly = Data with
    {
        Config = Data.Config with
        {
            Slm = Data.Config.Slm with { RelatedClicks = false, CoverAll = false, GoalAgent = false, Recipes = false },
            Routing = Data.Config.Routing with { GoalsInTextFields = false },
        },
    };

    /// <summary>The same, with a sentence of several orders left to it whole, which is not read order by order (29 Dec 2026).</summary>
    public static readonly UnderstandData WholeSentences = PlannerOnly with { Config = PlannerOnly.Config with { MaxChainedCommands = 1 } };

    private readonly FakeSpeechSource _speech = new(new ScriptedClock(10_000), firstUtteranceId: 1);

    public Run(FakeApp app = FakeApp.Outlook, ListState list = ListState.None, Understand.Assist.ILanguageAssist? assist = null,
        UnderstandData? data = null, Sequence? intentIds = null)
    {
        Screen = new FakeScreenModel(new ScriptedClock(9_000), app);
        if (list != ListState.None) Screen.SetListState(list);
        Pipeline = new UnderstandPipeline(data ?? Data, new ScriptedClock(10_000), intentIds, assist: assist);
    }

    /// <summary>Through ProcessAllAsync (block 6b included); the last result.</summary>
    public async Task<(ModeDecision Decision, Intent? Intent)> SayAsync(string line)
    {
        var speech = _speech.Parse(line);
        ContractSchema.AssertValid(speech);
        ContractSchema.AssertValid(Screen.Current);
        var results = await Pipeline.ProcessAllAsync(speech, Screen.Current);
        foreach (var (decision, intent) in results)
        {
            ContractSchema.AssertValid(decision);
            if (intent is not null) ContractSchema.AssertValid(intent);
        }
        return (results[^1].decision, results[^1].intent);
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
