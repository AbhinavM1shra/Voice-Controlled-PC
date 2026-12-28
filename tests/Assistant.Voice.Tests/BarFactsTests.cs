using System.Text.Json.Nodes;
using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using VoicePc;
using VoicePc.Feedback;
using VoicePc.Speech;
using Mode = Assistant.Contracts.Mode;

namespace Assistant.Voice.Tests;

/// <summary>Stage 6, step 2: what the feed says for our own bar, next to the partner's events: what became of each request, and in which words.</summary>
public class BarFactsTests
{
    private static readonly TimeSpan T0 = TimeSpan.FromSeconds(1);

    private static Intent Make(IntentAction action, JsonObject? args = null, IntentTarget? target = null, int id = 1, IntentKind kind = IntentKind.Command, IntentSource source = IntentSource.Speech) => new()
    {
        TMs = 1000, IntentId = id, UtteranceId = 7, SnapshotId = 900, Source = source, Kind = kind, Action = action, Target = target, Args = args ?? [], Confidence = 0.9, TStartMs = 500, TEndMs = 900,
    };

    private static ActionResult Result(Intent intent, ActionStatus status, string? error = null, SayMessage? say = null) => new()
    {
        TMs = 2000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = 900, Action = intent.Action, Target = intent.Target, Status = status, Verified = null, Method = ExecMethod.Shell,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = say, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static Did? Of(Intent intent, ActionStatus status, string? error = null, SayMessage? say = null) => BarFeed.WhatItDid(T0, intent, Result(intent, status, error, say), "Notepad");

    private static readonly Intent Send = Make(IntentAction.Invoke, target: new IntentTarget("c1", "Send", "Button", "Mail"));

    private static Intent Type(string text) => Make(IntentAction.TypeText, new JsonObject { ["text"] = text }, kind: IntentKind.Dictation);

    [Fact]
    public void What_was_done_is_said_with_the_app()
    {
        Assert.Equal((DidKind.Done, "Clicked Send in Mail"), Short(Of(Send, ActionStatus.Done)));
        var typed = Of(Type("Running late, see you at 7."), ActionStatus.Done)!;
        Assert.Equal((DidKind.Typed, "Typed 6 words in Notepad", 6, "Notepad", true), (typed.Kind, typed.Words, typed.Count, typed.App, typed.CanUndo));
        Assert.False(Of(Type("secret"), ActionStatus.Done, say: new SayMessage(SayKeys.TypedPassword, new JsonObject { ["chars"] = 6 }))!.CanUndo);
        Assert.Equal((DidKind.Volume, "Volume is 50%"), Short(Of(Make(IntentAction.SystemSet), ActionStatus.Done, say: Value("volume", "50%"))));
        Assert.Equal((DidKind.Volume, "Sound is off"), Short(Of(Make(IntentAction.SystemSet), ActionStatus.Done, say: Value("mute", "on"))));
        Assert.Equal((DidKind.Done, "Dark mode is on"), Short(Of(Make(IntentAction.SystemSet), ActionStatus.Done, say: Value("dark_mode", "on"))));
        Assert.Equal("You gave a thumbs up", Of(Make(IntentAction.SystemSet, new JsonObject { ["change"] = "+5" }, source: IntentSource.VisionGesture), ActionStatus.Done, say: Value("volume", "60%"))!.Why);
        Assert.Equal("You gave a thumbs down", Of(Make(IntentAction.SystemSet, new JsonObject { ["change"] = "-5" }, source: IntentSource.VisionGesture), ActionStatus.Done, say: Value("volume", "50%"))!.Why);
    }

    /// <summary>Read again on 24 Dec 2026: "click this" on an empty place said "Nothing to click here" and then "Didn’t catch that" over it, and "click 47" said nothing at all.</summary>
    [Fact]
    public async Task What_was_heard_well_is_never_called_not_heard()
    {
        var rig = new Rig(i => Result(i, ActionStatus.Dropped, say: new SayMessage(SayKeys.FailedNoSuchNumber, new JsonObject { ["number"] = 47 })));
        var pointed = new ModeDecision { TMs = 1000, UtteranceId = 1, SnapshotId = 900, Mode = Mode.Command, NormalizedText = "click this", Checks = new ModeChecks(true, true, true, true), DictationStyle = DictationStyle.Clean };
        rig.Feed.Routed(Fixtures.Speech("click this", 0.9), [(pointed, null)], "Nothing to click here. Say “click here” to click this spot.");
        var told = Assert.Single(rig.Got.OfType<Did>());
        Assert.Equal((DidKind.Failed, true), (told.Kind, told.IsQuiet)); // for the list; the message itself is there already

        rig.Got.Clear();
        rig.Feed.Routed(Fixtures.Speech("click", 0.9), [(pointed, null)]);
        Assert.Equal(DidKind.NotHeard, Assert.Single(rig.Got.OfType<Did>()).Kind);

        rig.Got.Clear();
        await rig.Bus.Publish(Make(IntentAction.None, new JsonObject { ["reason"] = "no_such_number", ["number"] = 47 }, kind: IntentKind.None));
        var number = Assert.Single(rig.Got.OfType<Did>());
        Assert.Equal((DidKind.NotFound, "There is no number 47"), (number.Kind, number.Words));
    }

    /// <summary>A phrase that does nothing is not offered.</summary>
    [Fact]
    public void Only_what_works_is_offered()
    {
        var offered = string.Join(" ", BarHelp.Sections(Fixtures.Data.Commands, Mode.Command).SelectMany(s => s.Items).Select(i => i.Phrase));
        Assert.DoesNotContain("show changes", offered);
        Assert.DoesNotContain("captions", offered);
        Assert.DoesNotContain("restore that", offered);
        Assert.Contains("scratch that", offered);
    }

    [Theory]
    [InlineData(ActionErrors.TargetGone, DidKind.NotFound, "Couldn’t find “Send”", "")]
    [InlineData(ActionErrors.FocusChanged, DidKind.OtherWindow, "Stopped: a different window is in front", "")]
    [InlineData(ActionErrors.ElevatedWindow, DidKind.CantControl, "Can’t control this window", "")]
    [InlineData(ActionErrors.NotEnabled, DidKind.Failed, "Couldn’t click Send", "It can’t be used right now")]
    [InlineData(ActionErrors.AppNotResponding, DidKind.Failed, "Couldn’t click Send", "The app doesn’t answer")]
    [InlineData(ActionErrors.Exception, DidKind.Failed, "Couldn’t click Send", "Something went wrong")]
    public void What_did_not_work_says_why(string error, DidKind kind, string words, string why)
    {
        var did = Of(Send, ActionStatus.Failed, error)!;
        Assert.Equal((kind, words, why), (did.Kind, did.Words, did.Why));
    }

    /// <summary>"Scratch that" and "undo" that took nothing away say so, and why: also for a screen reader.</summary>
    [Theory]
    [InlineData(IntentAction.Delete, SayKeys.FailedNotBeforeCursor, "Nothing was deleted", "My last words aren’t right before the cursor any more")]
    [InlineData(IntentAction.Undo, SayKeys.FailedNotBeforeCursor, "Nothing was undone", "My last words aren’t right before the cursor any more")]
    [InlineData(IntentAction.Delete, SayKeys.FailedCantReadBox, "Nothing was deleted", "I can’t read this box, so I don’t know which words are mine")]
    [InlineData(IntentAction.Undo, SayKeys.FailedNothingToUndo, "Nothing was undone", "I only undo what I did last here. Press Ctrl+Z for the rest")]
    public async Task What_was_left_alone_says_why(IntentAction action, string key, string words, string why)
    {
        var intent = Make(action, new JsonObject { ["scope"] = "last_dictation", ["recovery"] = "scratch_that" });
        var did = Of(intent, ActionStatus.Blocked, ActionErrors.NothingToDelete, new SayMessage(key, []))!;
        Assert.Equal((DidKind.Failed, words, why, false), (did.Kind, did.Words, did.Why, did.CanUndo));
        var rig = new Rig(i => Result(i, ActionStatus.Blocked, ActionErrors.NothingToDelete, new SayMessage(key, [])));
        await rig.Bus.Publish(intent with { IntentId = 5 });
        Assert.Equal($"{words}. {why}", Assert.Single(rig.Got.OfType<global::VoicePc.Execution.PlanFinished>()).Message);
    }

    /// <summary>Every code that Block 10 has gives words, and none shows the code itself.</summary>
    [Fact]
    public void Every_error_has_words() => Assert.All(ActionErrors.All.Where(e => e is not (ActionErrors.DuplicateIntentId or ActionErrors.DialogWaiting)), error =>
    {
        var did = Of(Send, ActionStatus.Failed, error)!;
        Assert.DoesNotContain("_", did.Words + did.Why, StringComparison.Ordinal);
        Assert.NotEqual("", did.Words);
    });

    [Fact]
    public void What_was_not_wanted_or_not_heard()
    {
        Assert.Equal((DidKind.Declined, "Nothing was sent"), Short(Of(Send, ActionStatus.Dropped)));
        Assert.Equal((DidKind.Declined, "Nothing was closed"), Short(Of(Make(IntentAction.CloseWindow), ActionStatus.Dropped)));
        Assert.Equal((DidKind.Declined, "Nothing was done"), Short(Of(Make(IntentAction.OpenApp), ActionStatus.Dropped)));
        Assert.Equal(DidKind.NotHeard, Of(Send, ActionStatus.Dropped, say: new SayMessage(SayKeys.FailedNotCaught, []))!.Kind);
        Assert.Equal(DidKind.Stopped, Of(Send, ActionStatus.Cancelled)!.Kind);
        Assert.Equal(DidKind.Failed, Of(Type("hello"), ActionStatus.Failed, say: new SayMessage(SayKeys.TypedToClipboard, new JsonObject { ["chars"] = 5 }))!.Kind);
    }

    /// <summary>The bar shows these in another way, or the user has just seen it.</summary>
    [Fact]
    public void Some_things_are_not_told()
    {
        Assert.True(Of(Make(IntentAction.ShowNumbers), ActionStatus.Done)!.IsQuiet); // it is in the list of what was heard
        Assert.True(Of(Make(IntentAction.PauseListening), ActionStatus.Done)!.IsQuiet);
        Assert.True(Of(Make(IntentAction.SetMode, new JsonObject { ["mode"] = "listening" }), ActionStatus.Done)!.IsQuiet);
        Assert.False(Of(Make(IntentAction.SetMode, new JsonObject { ["mode"] = "dictation" }), ActionStatus.Done)!.IsQuiet);
        Assert.Null(Of(Make(IntentAction.Scroll, source: IntentSource.VisionGesture), ActionStatus.Done));
        Assert.NotNull(Of(Make(IntentAction.Scroll), ActionStatus.Done));
    }

    // ---- Through the feed ------------------------------------------------------------------------------------------

    [Fact]
    public async Task His_events_are_the_same_and_ours_come_after_them()
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Done));
        await rig.Bus.Publish(Send with { IntentId = 5 });
        Assert.Equal(["PlanQueued", "StepStarted", "StepFinished", "PlanFinished", "Did"], rig.Names);
        // His model, and so his bar, makes of it what it did before.
        var model = new FeedbackModel();
        foreach (var e in rig.Got) model.Apply(e, T0);
        Assert.Equal(new ResultView(ResultKind.Success, "Click Send"), model.Snapshot(T0).Result);
    }

    /// <summary>"Start a numbered list, laptop, next item, charger": at the end stood "Typed 1 word", and it is a list.</summary>
    [Fact]
    public async Task A_list_by_voice_is_told_as_a_list()
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Done));
        rig.Feed.Front("Notepad");
        var start = Make(IntentAction.ListStart, new JsonObject { ["list_type"] = "numbered" });
        var next = Make(IntentAction.ListNext);
        var id = 20;
        async Task<List<string>> Said(params Intent[] parts)
        {
            rig.Got.Clear();
            foreach (var part in parts) await rig.Bus.Publish(part with { IntentId = ++id });
            return [.. rig.Got.OfType<Did>().Select(d => d.Words)];
        }
        var all = await Said(start, Type("Laptop"), next, Type("Charger"));
        Assert.Equal("Typed a list in Notepad", all[^1]);
        Assert.DoesNotContain(all, w => w.StartsWith("Typed 1 word", StringComparison.Ordinal) || w.Contains("next item", StringComparison.Ordinal));
        Assert.All(rig.Got.OfType<Did>(), d => Assert.False(d.CanUndo)); // "scratch that" would only take the last item away
        // Said item by item: each is told, and at the end the list.
        Assert.Equal(["Started a numbered list"], await Said(start with { UtteranceId = 31 }));
        Assert.Equal(["Typed 1 word in Notepad"], await Said(Type("Laptop") with { UtteranceId = 32 }));
        Assert.Equal(["Started the next item"], await Said(next with { UtteranceId = 33 }));
        Assert.Equal(["Typed a list in Notepad"], await Said(Make(IntentAction.ListEnd) with { UtteranceId = 34 }));
        // And afterwards a sentence is a sentence again; a list without anything in it is only ended.
        Assert.Equal(["Typed 2 words in Notepad"], await Said(Type("Thank you") with { UtteranceId = 35 }));
        Assert.Equal(["Started a numbered list", "Ended the list"], await Said(start with { UtteranceId = 36 }, Make(IntentAction.ListEnd) with { UtteranceId = 37 }));
    }

    [Fact]
    public async Task A_longer_request_tells_its_steps_and_one_end()
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Done));
        rig.Feed.StepsOf = _ => ["Open Mail", "Click New", "Click Send"];
        for (var step = 1; step <= 3; step++)
            await rig.Bus.Publish(Send with { IntentId = 10 + step, Args = new JsonObject { ["plan_id"] = 3, ["plan_step"] = step, ["plan_steps"] = 3 } });
        var ours = rig.Got.OfType<BarFact>().ToList();
        Assert.Equal([0, 1, 2], ours.OfType<Steps>().Select(s => s.Done));
        Assert.Equal("Did all 3 steps", Assert.Single(ours.OfType<Did>()).Words);
    }

    /// <summary>28 Dec 2026 (act.one_step_search): the browser, a new tab, the words and Enter are one step for Block 10 and four of the plan.</summary>
    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public async Task A_web_search_in_one_step_counts_as_all_it_does(int of, bool isTheEnd)
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Done));
        rig.Feed.StepsOf = _ => [.. Enumerable.Range(1, of).Select(n => $"Step {n}")];
        await rig.Bus.Publish(Send with { IntentId = 21, Args = new JsonObject { ["plan_id"] = 3, ["plan_step"] = 1, ["plan_steps"] = of, ["plan_together"] = 4 } });
        Assert.Equal(isTheEnd ? ["Did all 4 steps"] : [], rig.Got.OfType<Did>().Select(d => d.Words));
    }

    [Fact]
    public async Task A_step_that_fails_is_the_end_of_it()
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Failed, ActionErrors.TargetGone));
        rig.Feed.StepsOf = _ => ["Open Mail", "Click Send"];
        await rig.Bus.Publish(Send with { IntentId = 11, Args = new JsonObject { ["plan_id"] = 3, ["plan_step"] = 1, ["plan_steps"] = 2 } });
        Assert.Equal(DidKind.NotFound, Assert.Single(rig.Got.OfType<Did>()).Kind);
    }

    [Fact]
    public async Task An_app_that_asks_before_it_closes_is_no_failure()
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Done, say: new SayMessage(SayKeys.CloseDialogShown, new JsonObject { ["app"] = "Notepad" })));
        await rig.Bus.Publish(Make(IntentAction.CloseWindow, id: 6));
        Assert.Equal("Notepad", Assert.Single(rig.Got.OfType<AppAsks>()).App);
        Assert.True(Assert.Single(rig.Got.OfType<Did>()).IsQuiet);
    }

    [Fact]
    public void Words_that_were_not_understood_are_told()
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Done));
        rig.Feed.Routed(Heard("hm"), []);
        Assert.Equal(DidKind.NotHeard, rig.Got.OfType<Did>().Single().Kind);
        rig.Got.Clear();
        rig.Feed.Routed(Heard("see you tomorow"), [(Decision(Mode.Dictation), Make(IntentAction.TypeText, new JsonObject { ["reason"] = "unsure" }, kind: IntentKind.None))]);
        Assert.Equal(DidKind.NotTyped, rig.Got.OfType<Did>().Single().Kind);
        rig.Got.Clear();
        // Asleep it hears others, and says nothing about it.
        rig.Feed.Routed(Heard("hello"), [(Decision(Mode.Sleep), null)]);
        Assert.Empty(rig.Got.OfType<BarFact>());
        rig.Feed.Routed(Heard("bold"), [(Decision(Mode.Command), Make(IntentAction.AskUser, new JsonObject { ["question"] = "The Bold button or the Italic button?" }, kind: IntentKind.Clarify))]);
        Assert.Equal("The Bold button or the Italic button?", rig.Got.OfType<WhichOne>().Single().Question);
    }

    [Fact]
    public void The_app_in_front_is_told_once()
    {
        var rig = new Rig(intent => Result(intent, ActionStatus.Done));
        foreach (var app in (string[])["Mail", "Mail", "Notepad"]) rig.Feed.Front(app);
        Assert.Equal(["Mail", "Notepad"], rig.Got.OfType<InFront>().Select(f => f.App));
    }

    private static (DidKind, string) Short(Did? did) => (did!.Kind, did.Words);

    private static SayMessage Value(string property, string value) => new(SayKeys.SystemValue, new JsonObject { ["property"] = property, ["value"] = value });

    private static SpeechResult Heard(string text) => new()
    {
        TMs = 1000, UtteranceId = 7, Text = text, Confidence = 0.9, Words = [], Activation = Contracts.Activation.PushToTalk, EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "test",
    };

    /// <summary>"Quit voice control": what it asks, whatever app is in front, and what becomes of a no.</summary>
    [Fact]
    public async Task Quitting_says_what_goes_off()
    {
        var quit = Make(IntentAction.CloseWindow, new JsonObject { ["app"] = "Voice control", [Assistant.Act.Safety.SafetyGate.QuitHostArg] = true });
        var say = new SayMessage(SayKeys.ConfirmAsk, new JsonObject { ["reason"] = Assistant.Act.Safety.GateReasons.QuitHost, ["name"] = "Voice control" });
        var rig = new Rig(intent => Result(intent, ActionStatus.NeedsConfirm, say: say));
        rig.Feed.ThumbsUpAnswers = VoiceSession.ThumbsUpAnswers;
        rig.Feed.Front("Word");
        await rig.Bus.Publish(quit);
        var asks = Assert.Single(rig.Got.OfType<Asks>());
        Assert.Equal((AskWhy.Quit, "Quit Voice control", true), (asks.Why, asks.Does, asks.NeedsVoice));
        Assert.Equal("Quit Voice control? The microphone and camera go off. Say yes or no.", Assert.Single(rig.Got.OfType<VoicePc.Execution.UserNotice>()).Text);
        Assert.Equal((DidKind.Declined, "Voice control stays on"), Short(Of(quit, ActionStatus.Dropped, say: new SayMessage(SayKeys.ConfirmRejected, []))));
        Assert.Equal("Quit Voice control", Of(quit, ActionStatus.Done)!.Words);
    }

    /// <summary>28 Dec 2026: "Closed Voice control", said the bar, and it was still there and listening. Only the window had gone.</summary>
    [Theory]
    [InlineData("Voice control", "", "Closed the window. Voice control is still on")]
    [InlineData("Notepad", "Notepad", "Closed Notepad")]
    public async Task Closing_our_own_window_says_that_we_are_still_on(string front, string asked, string did)
    {
        var closed = new SayMessage(SayKeys.WindowClosed, new JsonObject { ["app"] = front });
        var asks = new SayMessage(SayKeys.ConfirmAsk, new JsonObject { ["reason"] = Assistant.Act.Safety.GateReasons.CloseWindow });
        var rig = new Rig(intent => intent.IntentId == 1 ? Result(intent, ActionStatus.NeedsConfirm, say: asks) : Result(intent, ActionStatus.Done, say: closed));
        rig.Feed.OurName = "Voice control";
        rig.Feed.Front(front);
        await rig.Bus.Publish(Make(IntentAction.CloseWindow, id: 1));
        await rig.Bus.Publish(Make(IntentAction.CloseWindow, id: 2));
        Assert.Equal((AskWhy.CloseWindow, asked), rig.Got.OfType<Asks>().Select(a => (a.Why, a.App)).Single());
        Assert.Equal(did, Assert.Single(rig.Got.OfType<Did>()).Words);
    }

    private static ModeDecision Decision(Mode mode) => new()
    {
        TMs = 1000, UtteranceId = 7, SnapshotId = 900, Mode = mode, NormalizedText = "", Checks = new ModeChecks(true, true, true, true), DictationStyle = DictationStyle.Clean,
    };

    private sealed class Rig : IIntentRunner
    {
        private readonly Func<Intent, ActionResult> _run;

        public Rig(Func<Intent, ActionResult> run)
        {
            _run = run;
            Bus = new IntentBus(this, new SystemClock());
            Feed.Published += Got.Add;
            Feed.Watch(Bus);
        }

        public BarFeed Feed { get; } = new(new AppClock(TimeSpan.Zero));
        public IntentBus Bus { get; }
        public List<SpeechEvent> Got { get; } = [];
        public IEnumerable<string> Names => Got.Select(e => e.GetType().Name);
        public event Action<ActionResult>? ResultReady;
        public Intent? Pending => null;

        public Task<ActionResult> Run(Intent intent)
        {
            var result = _run(intent);
            ResultReady?.Invoke(result);
            return Task.FromResult(result);
        }

        public Task<ActionResult>? Confirm() => null;
        public ActionResult? Reject() => null;
    }
}
