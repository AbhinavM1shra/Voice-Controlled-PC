using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.Chat;
using Assistant.Understand.Config;
using Assistant.Understand.Text;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// "Think more" (21 Dec 2026): saying it answers the last thing said again, with the model thinking first, as long as
/// chat.think_more_tokens and chat.think_more_timeout_ms allow.
/// </summary>
public class ThinkMoreTests
{
    private static readonly UnderstandData V2 = Run.Data with
    {
        Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 }, Chat = Run.Data.Config.Chat with { ThinkMoreTokens = new ChatConfig().ThinkMoreTokens } },
    };

    /// <summary>Plans each sentence with the next line of <paramref name="plans"/>; answers "answer" with one text and "think" with another.</summary>
    private sealed class Talker(params string[] plans) : ILanguageAssist
    {
        private int _next;
        /// <summary>A plan that is thought over never comes.</summary>
        public bool ThinksForever { get; init; }
        public volatile bool IsThinking;
        public List<SlmChatRequest> Chats { get; } = [];
        public List<SlmToolRequest> Plans { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) =>
            Task.FromResult<SlmReply?>(new SlmReply(request.Ask == SlmAsk.Remark ? "yes" : "0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            lock (Plans) Plans.Add(request);
            if (ThinksForever && request.Think is not null)
            {
                IsThinking = true;
                return Task.Delay(Timeout.Infinite, ct).ContinueWith<SlmToolReply?>(_ => throw new OperationCanceledException(ct), TaskScheduler.Default);
            }
            var plan = _next < plans.Length ? plans[_next++] : "none";
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(request.ReadLines?.Invoke(plan) ?? [], plan));
        }

        public Task<SlmReply?> ChatAsync(SlmChatRequest request, CancellationToken ct)
        {
            lock (Chats) Chats.Add(request);
            var text = request.Purpose switch
            {
                "think" => "William Shakespeare wrote it.",
                "answer" => "Christopher Marlowe wrote it.",
                _ => "Thank you all for coming.",
            };
            return Task.FromResult<SlmReply?>(new SlmReply(text, 1) { Thought = request.Think is not null });
        }
    }

    private sealed class Talk(Talker talker, UnderstandData? data = null)
    {
        public Run Run { get; } = new(assist: talker, data: data ?? V2);
        public List<string> Answers { get; } = [];
        public List<string> Notices { get; } = [];
        private readonly FakeSpeechSource _speech = new(new ScriptedClock(10_000));

        public async Task<Intent> SayAsync(string line)
        {
            Run.Pipeline.Escalation.Answered -= OnAnswer;
            Run.Pipeline.Escalation.Answered += OnAnswer;
            Run.Pipeline.Escalation.ChatNotice -= OnNotice;
            Run.Pipeline.Escalation.ChatNotice += OnNotice;
            Run.Screen.SetFieldFocused(false);
            var results = await Run.Pipeline.ProcessAllAsync(_speech.Parse(line), Run.Screen.Current);
            var intent = results[^1].intent!;
            ContractSchema.AssertValid(intent);
            await Task.Delay(50); // answers come beside the plan
            return intent;
        }

        private void OnAnswer(int id, string answer)
        {
            lock (Answers) Answers.Add(answer);
        }

        private void OnNotice(int id, string notice)
        {
            lock (Notices) Notices.Add(notice);
        }
    }

    [Theory]
    [InlineData("think more", true)]
    [InlineData("think harder", true)]
    [InlineData("computer think about it again", true)]
    [InlineData("hey computer can you think more about that", true)]
    [InlineData("please think a bit harder", true)]
    [InlineData("could you think it over", true)]
    [InlineData("think properly", true)]
    [InlineData("try harder", true)]
    [InlineData("think", false)]
    [InlineData("i think", false)]
    [InlineData("i think more people will come", false)]
    [InlineData("think of a name for my cat", false)]
    [InlineData("what do you think about it", false)]
    public void Asking_to_think_more_is_the_whole_sentence(string heard, bool asks) =>
        Assert.Equal(asks, ChatPrompts.AsksToThinkMore(TextNorm.Parts(TextNorm.Simplify(heard)), ["computer"]));

    [Fact]
    public async Task Think_more_answers_the_last_question_again_with_thinking_on()
    {
        var talker = new Talker("reply who wrote romeo and juliet");
        var talk = new Talk(talker);
        await talk.SayAsync("who wrote romeo and juliet | 0.95");
        var again = await talk.SayAsync("think more | 0.95");

        Assert.Equal((IntentKind.None, SlmEscalation.ReasonAnswers), (again.Kind, again.Args["reason"]!.GetValue<string>()));
        Assert.True(again.Args["chat_think_more"]!.GetValue<bool>());
        Assert.Equal(["Christopher Marlowe wrote it.", "William Shakespeare wrote it."], talk.Answers);
        var think = Assert.Single(talker.Chats, c => c.Purpose == "think");
        Assert.Equal(new ChatConfig().ThinkMoreTokens, think.Think);
        Assert.Contains("They said: who wrote romeo and juliet", think.UserPrompt);
        Assert.Contains("You answered before: \"Christopher Marlowe wrote it.\"", think.UserPrompt);
        Assert.DoesNotContain(think.Turns, t => t.Assistant.Contains("Marlowe", StringComparison.Ordinal)); // the wrong answer does not steer it
        Assert.Null(Assert.Single(talker.Chats, c => c.Purpose == "answer").Think); // ordinary answers do not think
        Assert.Contains(talk.Notices, n => n.StartsWith("Thinking it over", StringComparison.Ordinal));
        Assert.Equal(1, talk.Run.Pipeline.Escalation.History.Turns.Count(t => t.User == "who wrote romeo and juliet"));
    }

    [Fact]
    public async Task A_question_planned_as_nothing_is_planned_again_with_thinking_on()
    {
        // Chat bench, 21 Dec 2026: "who wrote romeo and juliet" was planned as none.
        var talker = new Talker("none", "reply who wrote romeo and juliet");
        var talk = new Talk(talker);
        await talk.SayAsync("who wrote romeo and juliet | 0.95");
        Assert.Contains("I didn't know what to do with that. Should I think more about it? Say yes.", talk.Notices);
        Assert.Null(talker.Plans[0].Think);

        var again = await talk.SayAsync("computer think harder | 0.95");
        Assert.Equal(2, talker.Plans.Count);
        Assert.Equal(new ChatConfig().ThinkMoreTokens, talker.Plans[1].Think);
        Assert.True(talker.Plans[1].Beside); // commands said meanwhile are not held up
        Assert.Contains("who wrote romeo and juliet", talker.Plans[1].UserPrompt);
        Assert.True(again.Args[SlmEscalation.ThinkMoreArg]!.GetValue<bool>());
        Assert.Equal(new ChatConfig().ThinkMoreTokens, Assert.Single(talker.Chats).Think); // its answer thinks too
        Assert.Contains("William Shakespeare wrote it.", talk.Answers);
    }

    [Fact]
    public async Task A_question_taken_for_a_command_is_planned_again_with_thinking_on()
    {
        // Chat bench, 21 Dec 2026: "open the calculator and what is the tallest animal" opened Calculator only.
        var talker = new Talker("open calculator", "open calculator\nreply what is the tallest animal");
        var talk = new Talk(talker);
        await talk.SayAsync("open the calculator and what is the tallest animal | 0.95");
        await talk.SayAsync("think about it again | 0.95");
        Assert.Equal(new ChatConfig().ThinkMoreTokens, talker.Plans[^1].Think);
        Assert.Contains("open the calculator and what is the tallest animal", talker.Plans[^1].UserPrompt);
        Assert.Contains(talker.Chats, c => c.Purpose == "think");
    }

    [Fact]
    public async Task Yes_to_the_offer_thinks_it_over_and_no_does_not()
    {
        var talker = new Talker("none", "reply who wrote romeo and juliet");
        var talk = new Talk(talker);
        await talk.SayAsync("who wrote romeo and juliet | 0.95");
        await talk.SayAsync("yes please | 0.95");
        Assert.Equal(new ChatConfig().ThinkMoreTokens, talker.Plans[^1].Think);
        Assert.Contains("William Shakespeare wrote it.", talk.Answers);

        var other = new Talker("none");
        var declined = new Talk(other);
        await declined.SayAsync("who wrote romeo and juliet | 0.95");
        await declined.SayAsync("no | 0.95");
        Assert.All(other.Plans, p => Assert.Null(p.Think));
        Assert.Contains("Okay.", declined.Notices);
        await declined.SayAsync("yes | 0.95"); // the offer is gone
        Assert.All(other.Plans, p => Assert.Null(p.Think));
    }

    [Fact]
    public async Task A_plan_that_cannot_be_used_carries_the_offer_for_the_bar()
    {
        var talker = new Talker("frobnicate the thing", "frobnicate the thing", "open calculator");
        var talk = new Talk(talker);
        var failed = await talk.SayAsync("click the frobnicator please | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, failed.Args["reason"]!.GetValue<string>());
        Assert.True(failed.Args[SlmEscalation.ThinkOfferedArg]!.GetValue<bool>());
        await talk.SayAsync("yes | 0.95");
        Assert.Equal(new ChatConfig().ThinkMoreTokens, talker.Plans[^1].Think);
    }

    /// <summary>28 Dec 2026: turned off, because it took long and nothing came of it. Then nothing offers it, a "yes" is no answer to it, and nothing thinks.</summary>
    [Fact]
    public async Task As_the_app_has_it_nothing_is_thought_over()
    {
        var talker = new Talker("frobnicate the thing", "frobnicate the thing", "none", "none");
        var talk = new Talk(talker, V2 with { Config = V2.Config with { Chat = UnderstandData.Load().Config.Chat } });
        var failed = await talk.SayAsync("click the frobnicator please | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, failed.Args["reason"]!.GetValue<string>());
        Assert.Null(failed.Args[SlmEscalation.ThinkOfferedArg]);
        await talk.SayAsync("yes | 0.95");
        await talk.SayAsync("think more | 0.95");
        Assert.DoesNotContain(talk.Notices, n => n.Contains("hink", StringComparison.Ordinal));
        Assert.All(talker.Plans, p => Assert.Null(p.Think));
        Assert.All(talker.Chats, c => Assert.Null(c.Think));
        Assert.False(talk.Run.Pipeline.Escalation.IsThinkingOver);
    }

    /// <summary>28 Dec 2026: "yes" to that took 18 and 12 seconds, and what was named was still not on the screen.</summary>
    [Fact]
    public async Task What_is_not_on_the_screen_is_not_thought_over()
    {
        var talk = new Talk(new Talker("click the frobnicator", "click the frobnicator"));
        var failed = await talk.SayAsync("click the frobnicator please | 0.95");
        Assert.Equal((SlmEscalation.ReasonInvalid, SlmEscalation.RejectedKind.NotOnScreen), (failed.Args["reason"]!.GetValue<string>(), failed.Args[SlmEscalation.RejectedKindArg]!.GetValue<string>()));
        Assert.Null(failed.Args[SlmEscalation.ThinkOfferedArg]);
        Assert.DoesNotContain(talk.Notices, n => n.Contains("think more", StringComparison.Ordinal));
    }

    /// <summary>28 Dec 2026: 49 seconds of thinking for nothing, and all that was said meanwhile waited, and then ran in another window.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Thinking_over_a_request_ends_when_something_else_is_said_or_after_a_while(bool saidSomethingElse)
    {
        var talker = new Talker("frobnicate the thing", "frobnicate the thing") { ThinksForever = true };
        var data = V2 with { Config = V2.Config with { Chat = V2.Config.Chat with { ThinkMoreStepsMs = saidSomethingElse ? 60_000 : 300 } } };
        var talk = new Talk(talker, data);
        var escalation = talk.Run.Pipeline.Escalation;
        await talk.SayAsync("click the frobnicator please | 0.95");
        Assert.False(escalation.IsThinkingOver);
        Assert.False(escalation.StopThinking());
        var thinking = talk.SayAsync("yes | 0.95");
        if (saidSomethingElse)
        {
            for (var i = 0; i < 500 && !talker.IsThinking; i++) await Task.Delay(10);
            Assert.True(escalation.IsThinkingOver);
            Assert.True(escalation.StopThinking());
        }
        var ended = await thinking.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((IntentKind.None, saidSomethingElse ? SlmEscalation.ReasonTold : SlmEscalation.ReasonUnavailable), (ended.Kind, ended.Args["reason"]!.GetValue<string>()));
        Assert.Equal(!saidSomethingElse, talk.Notices.Contains("I thought for too long and gave up."));
        Assert.False(escalation.IsThinkingOver);
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("think more", true)]
    [InlineData("no", false)]
    [InlineData("scroll down", false)]
    public void Only_a_yes_means_the_thinking(string said, bool means) =>
        Assert.Equal(means, new Talk(new Talker()).Run.Pipeline.Escalation.WantsItThoughtOver(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(said + " | 0.95")));

    // ---- 28 Dec 2026, field log: a click failed, "Should I think more?", "yes", and four commands waited 146 s behind it ----

    /// <summary>Plans "open calculator" at once; with thinking on it never answers, only ends when it is cancelled.</summary>
    private sealed class Ponderer : ILanguageAssist
    {
        public TaskCompletionSource Thinking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Thoughts;
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) =>
            Task.FromResult<SlmReply?>(new SlmReply(request.Ask == SlmAsk.Remark ? "yes" : "0", 0.9));

        public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Think is not null)
            {
                Interlocked.Increment(ref Thoughts);
                Thinking.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return new SlmToolReply(request.ReadLines?.Invoke("open calculator") ?? [], "open calculator");
        }
    }

    private static ActionResult Failed(Intent step, string error) => new()
    {
        TMs = 20_000, IntentId = step.IntentId, UtteranceId = step.UtteranceId, SnapshotId = step.SnapshotId,
        Action = step.Action, Target = step.Target, Status = ActionStatus.Failed, Verified = null, Method = ExecMethod.None,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    /// <summary>A plan that stopped, and the yes to thinking it over, which is being thought over now.</summary>
    private static async Task<(Run Run, List<string> Notices, FakeSpeechSource Speech, Ponderer Assist)> Offered()
    {
        var assist = new Ponderer();
        var run = new Run(assist: assist, data: V2);
        var notices = new List<string>();
        run.Pipeline.Escalation.ChatNotice += (_, n) => { lock (notices) notices.Add(n); };
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var step = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("could you get the calculator thing up | 0.95"), run.Screen.Current)).intent!;
        for (var tries = 0; tries < 5; tries++)
        {
            var next = await run.Pipeline.NextStepAsync(Failed(step, ActionErrors.AppNotFound), run.Screen.Current);
            if (next.Intents is not [var repair, ..])
            {
                Assert.EndsWith(SlmEscalation.ThinkOfferLine, next.Notice);
                return (run, notices, speech, assist);
            }
            step = repair;
        }
        throw new InvalidOperationException("the plan did not stop");
    }

    [Theory]
    [InlineData(true)]  // new words
    [InlineData(false)] // the bar's stop button
    public async Task Thinking_it_over_gives_way_at_once(bool words)
    {
        var (run, notices, speech, assist) = await Offered();
        var yes = speech.Parse("yes | 0.95");
        var thinking = run.Pipeline.ProcessAllAsync(yes, run.Screen.Current);
        await assist.Thinking.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(thinking.IsCompleted);

        Assert.True(run.Pipeline.Escalation.StopThinking(words ? yes.UtteranceId + 1 : 0));
        var ended = Assert.Single(await thinking.WaitAsync(TimeSpan.FromSeconds(5))).intent!;
        Assert.Equal((IntentKind.None, SlmEscalation.ReasonTold), (ended.Kind, ended.Args["reason"]!.GetValue<string>()));
        Assert.Contains("Stopped thinking about it.", notices);
        Assert.False(run.Pipeline.Escalation.StopThinking()); // nothing left to stop

        var after = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("could you get the calculator thing up | 0.95"), run.Screen.Current)
            .WaitAsync(TimeSpan.FromSeconds(5))).intent!;
        Assert.Equal(IntentAction.OpenApp, after.Action);
    }

    [Fact]
    public async Task A_yes_with_newer_words_waiting_behind_it_does_not_start_to_think()
    {
        var (run, _, speech, assist) = await Offered();
        var yes = speech.Parse("yes | 0.95");
        run.Pipeline.Escalation.StopThinking(yes.UtteranceId);     // its own words, as the session reports them
        run.Pipeline.Escalation.StopThinking(yes.UtteranceId + 1); // and the next ones, before the yes had its turn
        var ended = Assert.Single(await run.Pipeline.ProcessAllAsync(yes, run.Screen.Current).WaitAsync(TimeSpan.FromSeconds(5))).intent!;
        Assert.Equal(IntentKind.None, ended.Kind);
        Assert.Equal(0, assist.Thoughts);
    }

    /// <summary>The first plan never comes; the ones after it do.</summary>
    private sealed class Stuck(int from) : ILanguageAssist
    {
        private int _asked;
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) =>
            Task.FromResult<SlmReply?>(new SlmReply(request.Ask == SlmAsk.Remark ? "yes" : "0", 0.9));

        public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (!request.Prewarm && Interlocked.Increment(ref _asked) == from)
            {
                Asked.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return new SlmToolReply(request.ReadLines?.Invoke("open calculator") ?? [], "open calculator");
        }
    }

    [Fact]
    public async Task Stop_ends_the_words_being_worked_out_at_once()
    {
        var assist = new Stuck(from: 1);
        var run = new Run(assist: assist, data: V2);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var working = run.Pipeline.ProcessAllAsync(speech.Parse("could you get the calculator thing up | 0.95"), run.Screen.Current);
        await assist.Asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(run.Pipeline.Escalation.StopThinking(99)); // new words alone do not end an ordinary command
        Assert.True(run.Pipeline.Escalation.StopPlanning());
        var ended = Assert.Single(await working.WaitAsync(TimeSpan.FromSeconds(2))).intent!;
        Assert.Equal((IntentKind.None, SlmEscalation.ReasonTold), (ended.Kind, ended.Args["reason"]!.GetValue<string>()));
        Assert.False(run.Pipeline.Escalation.AnyQueued);
        Assert.False(run.Pipeline.Escalation.StopPlanning());
    }

    [Fact]
    public async Task Stop_ends_the_next_step_being_worked_out_at_once()
    {
        var assist = new Stuck(from: 2);
        var run = new Run(assist: assist, data: V2);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var step = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("could you get the calculator thing up | 0.95"), run.Screen.Current)).intent!;
        var repairing = run.Pipeline.NextStepAsync(Failed(step, ActionErrors.AppNotFound), run.Screen.Current);
        await assist.Asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(run.Pipeline.Escalation.StopPlanning());
        var next = await repairing.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(next.Intents);
        Assert.Null(next.Notice);
        Assert.False(run.Pipeline.Escalation.AnyQueued);
    }

    [Fact]
    public async Task A_step_that_failed_by_a_fault_in_the_app_is_not_offered()
    {
        var run = new Run(assist: new Ponderer(), data: V2);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var step = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("could you get the calculator thing up | 0.95"), run.Screen.Current)).intent!;
        PlanNext next;
        do
        {
            next = await run.Pipeline.NextStepAsync(Failed(step, ActionErrors.Exception), run.Screen.Current);
            if (next.Intents.Count > 0) step = next.Intents[0];
        }
        while (next.Intents.Count > 0);
        Assert.NotNull(next.Notice);
        Assert.DoesNotContain(SlmEscalation.ThinkOfferLine, next.Notice);
    }

    [Fact]
    public async Task A_remark_said_hands_free_is_not_offered()
    {
        var talk = new Talk(new Talker("none"));
        await talk.SayAsync("lovely weather we are having today | 0.95 | hands_free");
        Assert.DoesNotContain(talk.Notices, n => n.Contains("think more", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_plan_that_stops_part_way_is_offered()
    {
        var talk = new Talk(new Talker("open calculator"));
        var first = await talk.SayAsync("it is time for the calculator | 0.95");
        var failed = new ActionResult
        {
            TMs = 20_000, IntentId = first.IntentId, UtteranceId = first.UtteranceId, SnapshotId = first.SnapshotId,
            Action = first.Action, Target = first.Target, Status = ActionStatus.Failed, Verified = false, Method = ExecMethod.Shell,
            StateBefore = null, StateAfter = null, Error = "no window came up", Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
        };
        var next = await talk.Run.Pipeline.NextStepAsync(failed, talk.Run.Screen.Current);
        Assert.EndsWith("Should I think more about it? Say yes.", next.Notice);
        Assert.Contains("(failed)", Assert.Single(talk.Run.Pipeline.State.RecentSaid));
    }

    [Fact]
    public async Task The_planner_is_told_the_last_three_things_said()
    {
        // "open notepad" is the grammar's; the rest go to the planner.
        var talker = new Talker("reply how are you", "none", "none", "none");
        var talk = new Talk(talker);
        await talk.SayAsync("open notepad | 0.95");
        await talk.SayAsync("how are you | 0.95");
        await talk.SayAsync("good morning to you | 0.95");
        Assert.Contains("Said just before, oldest first (to understand words like \"it\" or \"that\"; never do these again): \"open notepad\" - open app notepad\n", talker.Plans[0].UserPrompt);
        Assert.Contains("\"open notepad\" - open app notepad; \"how are you\" - answered\n", talker.Plans[1].UserPrompt);
        await talk.SayAsync("good night to you | 0.95");
        await talk.SayAsync("see you then | 0.95");
        Assert.Equal(4, talker.Plans.Count);
        Assert.DoesNotContain("open notepad", talker.Plans[3].UserPrompt); // three at most
        var off = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { RecentSaid = 0 } } };
        var quiet = new Talker("none");
        var run = new Run(assist: quiet, data: off);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        await run.Pipeline.ProcessAllAsync(speech.Parse("open notepad | 0.95"), run.Screen.Current);
        await run.Pipeline.ProcessAllAsync(speech.Parse("how are you | 0.95"), run.Screen.Current);
        Assert.DoesNotContain("Said just before", Assert.Single(quiet.Plans).UserPrompt);
    }

    [Fact]
    public async Task Think_more_with_nothing_said_before_only_says_so()
    {
        var talker = new Talker();
        var talk = new Talk(talker);
        var intent = await talk.SayAsync("think more | 0.95");
        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Empty(talker.Chats);
        Assert.Contains("There's nothing for me to think more about.", talk.Notices);
    }

    [Fact]
    public async Task Written_text_is_not_thought_over()
    {
        var talker = new Talker("compose a thank you note");
        var talk = new Talk(talker);
        await talk.SayAsync("write a thank you note | 0.95");
        await talk.SayAsync("think more | 0.95");
        Assert.DoesNotContain(talker.Chats, c => c.Purpose == "think");
        Assert.Contains(talk.Notices, n => n.StartsWith("I can think more about answers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Think_more_is_planned_as_any_sentence_when_turned_off()
    {
        var off = V2 with { Config = V2.Config with { Chat = V2.Config.Chat with { ThinkMoreTokens = 0 } } };
        var talker = new Talker("reply who wrote romeo and juliet", "none");
        var run = new Run(assist: talker, data: off);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        await run.Pipeline.ProcessAllAsync(speech.Parse("who wrote romeo and juliet | 0.95"), run.Screen.Current);
        await run.Pipeline.ProcessAllAsync(speech.Parse("think more | 0.95"), run.Screen.Current);
        await Task.Delay(50);
        Assert.DoesNotContain(talker.Chats, c => c.Purpose == "think");
        Assert.All(talker.Plans, p => Assert.Null(p.Think));
    }

    [Fact]
    public void Understand_yaml_has_think_more_turned_off()
    {
        var config = UnderstandData.Load().Config;
        Assert.Equal((0, 300_000, 30_000, 10, 30), (config.Chat.ThinkMoreTokens, config.Chat.ThinkMoreTimeoutMs, config.Chat.ThinkMoreStepsMs, config.Chat.ThinkMoreWithinMin, config.Chat.ThinkOfferS));
        Assert.Equal(3, config.Slm.RecentSaid);
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("yeah please", true)]
    [InlineData("okay", true)]
    [InlineData("sure go ahead", null)]
    [InlineData("go ahead", true)]
    [InlineData("yes think more", true)]
    [InlineData("no", false)]
    [InlineData("no thanks", false)]
    [InlineData("never mind", false)]
    [InlineData("open notepad", null)]
    public void Yes_and_no_to_the_offer(string heard, bool? yes) =>
        Assert.Equal(yes, ChatPrompts.YesOrNo(TextNorm.Parts(TextNorm.Simplify(heard))));

    // ---- The request to the server ---------------------------------------------------------------

    /// <summary>Answers each chat request with the next (content, finish_reason, reasoning_content).</summary>
    private sealed class Server(params (string Content, string Finish, string? Reasoning)[] answers) : HttpMessageHandler
    {
        private int _next;
        public List<JsonObject> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var json = """{"data":[{"id":"OpenVINO/Qwen3.5-4B-int4-ov"}]}""";
            if (request.Method == HttpMethod.Post)
            {
                Bodies.Add((JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!);
                var (content, finish, reasoning) = answers[Math.Min(_next++, answers.Length - 1)];
                var message = new JsonObject { ["content"] = content };
                if (reasoning is not null) message["reasoning_content"] = reasoning;
                json = new JsonObject
                {
                    ["choices"] = new JsonArray(new JsonObject { ["finish_reason"] = finish, ["message"] = message }),
                    ["usage"] = new JsonObject { ["prompt_tokens"] = 300, ["completion_tokens"] = 900 },
                }.ToJsonString();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static async Task<(SlmReply? Reply, Server Server)> AskAsync(params (string, string, string?)[] answers)
    {
        var server = new Server(answers);
        using var assist = new OpenVinoAssist(V2.Config.Slm, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        var request = new SlmChatRequest(ChatPrompts.AnswerSystem, [], "They said: who wrote romeo and juliet", 200, 0.7) { Purpose = "think", Think = 4096 };
        return (await assist.ChatAsync(request, CancellationToken.None), server);
    }

    [Fact]
    public async Task A_thinking_answer_turns_thinking_on_and_keeps_only_the_answer()
    {
        var (reply, server) = await AskAsync(("<think>Romeo and Juliet is a play from the 1590s by Shakespeare.</think>\n\nWilliam Shakespeare wrote it.", "stop", null));
        Assert.Equal("William Shakespeare wrote it.", reply!.Text);
        Assert.True(reply.Thought);
        var body = Assert.Single(server.Bodies);
        Assert.True(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Equal(200 + 4096, body["max_tokens"]!.GetValue<int>());

        var (split, _) = await AskAsync(("William Shakespeare wrote it.", "stop", "It is a play by Shakespeare."));
        Assert.Equal("William Shakespeare wrote it.", split!.Text);
    }

    [Fact]
    public async Task Thinking_cut_off_is_finished_by_a_request_that_does_not_think()
    {
        var (reply, server) = await AskAsync(("<think>The play is from the 1590s and its author is", "length", null), ("William Shakespeare wrote it.", "stop", null));
        Assert.Equal("William Shakespeare wrote it.", reply!.Text);
        Assert.Equal(2, server.Bodies.Count);
        var second = server.Bodies[1];
        Assert.False(second["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Equal(200, second["max_tokens"]!.GetValue<int>());
        Assert.Contains("Your notes so far: The play is from the 1590s and its author is", second["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>());
    }
}
