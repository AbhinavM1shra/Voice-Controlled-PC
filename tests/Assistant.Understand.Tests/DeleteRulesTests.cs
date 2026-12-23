using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>22 Dec 2026: nothing is deleted that was not asked for, and the question before a delete says what goes.</summary>
public class DeleteRulesTests
{
    private static readonly UnderstandData V2 = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2, StreamLines = true } } };
    private static readonly SlmPlanner Planner = new Run(data: V2).Pipeline.Escalation.Planner;

    private static ScreenSnapshot Explorer
    {
        get
        {
            var run = new Run(data: V2);
            run.Screen.SetFieldFocused(false);
            var screen = run.Screen.Current;
            ControlInfo File(string id, string name) => screen.Controls[0] with { Id = id, Name = name, ControlType = "ListItem", Enabled = true, Patterns = [ControlPattern.SelectionItem] };
            return screen with { FocusedApp = screen.FocusedApp with { Name = "File Explorer" }, Controls = [File("c1", "Old"), File("c2", "Plan"), File("c3", "Logs")] };
        }
    }

    private static IReadOnlyList<PlannedStep> Steps(string plan) =>
        Planner.Read(new ShortPlanner(V2.Config.Slm, V2.Settings, V2.ShortExamples, V2.ShortApps).Read(plan), out _)!;

    private static IReadOnlyList<PlannedStep> Kept(string plan, string heard) => SlmPlanner.KeepSaid(Steps(plan), heard, out _, relatedClicks: true, screen: Explorer);

    [Theory]
    [InlineData("tidy up in here")]
    [InlineData("sort out these files")]
    [InlineData("organise this folder")]
    [InlineData("clean this lot up")]
    [InlineData("clear up in here")]
    [InlineData("open the recycle bin")]
    [InlineData("don't delete the old plan")]
    public void Without_a_word_for_it_no_part_of_a_plan_with_a_delete_runs(string heard) => Assert.Empty(Kept("new_folder archive\ndelete old\ndelete plan", heard));

    [Theory]
    [InlineData("delete the old one", "delete old")]
    [InlineData("get rid of the old file", "delete old")]
    [InlineData("throw the logs away", "delete logs")]
    [InlineData("bin the plan", "delete plan")]
    [InlineData("remove this", "delete this")]
    [InlineData("i want the old file gone", "delete old")]
    [InlineData("delete everything in here", "keys ctrl+a\nkeys delete")]
    [InlineData("delete the last word i wrote", "keys ctrl+backspace")]
    public void A_delete_that_was_asked_for_stays(string heard, string plan) => Assert.Equal(Steps(plan).Count, Kept(plan, heard).Count);

    [Fact]
    public void A_file_nobody_named_is_not_deleted() => Assert.Empty(Kept("delete plan", "delete the holiday photos"));

    [Theory]
    [InlineData("start over", 2)]
    [InlineData("read me the news", 0)]
    public void In_a_document_everything_selected_and_backspace_is_a_delete_too(string heard, int steps)
    {
        var kept = SlmPlanner.KeepSaid(Steps("keys ctrl+a\nkeys backspace"), heard, out _, screen: new Run(data: V2).Screen.Current);
        Assert.Equal(steps, kept.Count);
        if (steps > 0) Assert.Equal("delete", kept[1].Text("keys")); // the key Block 9 asks about
    }

    [Theory]
    [InlineData("delete the old file", "delete")]
    [InlineData("delete the old file for good", "shift+delete")]
    public void Past_the_recycle_bin_only_when_asked(string heard, string keys) =>
        Assert.Equal(keys, DeleteRules.OneWay([new PlannedStep(SlmPlanner.PressKeys, new() { ["keys"] = "shift+delete" })], heard)[0].Text("keys"));

    [Fact]
    public void The_question_names_the_files()
    {
        var three = Steps("delete old\ndelete plan\ndelete logs");
        Assert.Equal("Delete 3 files: old, plan and logs", SlmPlanner.ReadBack(three));
        Assert.Equal("Delete 3 files: old.txt, plan and logs", DeleteRules.ReadBack(three, from: 1, picked: "old.txt"));
        Assert.Equal("Delete 2 files: plan and logs", DeleteRules.ReadBack(three, from: 3));
        Assert.Equal("Delete 8 files: a1, a2, a3, a4, a5 and 3 more", SlmPlanner.ReadBack([.. Enumerable.Range(1, 8).SelectMany(n => Steps($"delete a{n}"))]));
        Assert.Equal("Delete everything in this folder (3 items on the screen)", DeleteRules.ReadBack(Steps("keys ctrl+a\nkeys delete"), from: 1, screen: Explorer));
    }

    /// <summary>One answer, streamed as the server does: the first whole line may start early.</summary>
    private sealed class Answers(string answer) : ILanguageAssist
    {
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public bool OfferedEarly { get; private set; }
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply(request.Ask is SlmAsk.Remark or SlmAsk.NamesWindow ? "yes" : "0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            if (request.ReadFirstLine is { } first && OpenAiCompatibleAssist.FirstWholeLine(answer) is { } line && first(line) is { } call)
            {
                OfferedEarly = true;
                request.OnCall?.Invoke(call);
            }
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(request.ReadLines?.Invoke(answer) ?? [], answer));
        }
    }

    [Fact]
    public async Task A_delete_never_starts_early_and_its_question_says_which_files()
    {
        var assist = new Answers("delete old\ndelete plan\n");
        var run = new Run(assist: assist, data: V2);
        var intents = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("please get rid of the old one and the plan | 0.95"), Explorer);
        var pick = intents[^1].intent!;
        Assert.False(assist.OfferedEarly);
        Assert.Equal("Old", pick.Target!.Name); // selecting it runs without a question
        var next = await run.Pipeline.NextStepAsync(new ActionResult
        {
            TMs = 20_000, IntentId = pick.IntentId, UtteranceId = pick.UtteranceId, SnapshotId = pick.SnapshotId, Action = pick.Action, Target = pick.Target, Status = ActionStatus.Done,
            Verified = true, Method = ExecMethod.UiAutomation, StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
        }, Explorer);
        var delete = Assert.Single(next.Intents);
        ContractSchema.AssertValid(delete);
        Assert.Equal(IntentAction.PressKeys, delete.Action);
        Assert.Equal("Delete 2 files: Old and plan", delete.Args[SlmEscalation.ReadBackArg]!.GetValue<string>());
    }
}
