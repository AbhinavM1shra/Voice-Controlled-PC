using System.Diagnostics;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using VoicePc;
using VoicePc.Audio;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Speech;
using Mode = Assistant.Contracts.Mode;

namespace Assistant.Voice.Tests;

/// <summary>
/// Stage 3, step 3: the bar is hidden and shown again while the engine runs. The bars here are not on the screen, but what
/// they show is decided by the partner's own model, as in his bar.
/// </summary>
public class BarKeeperTests : IBarOwner
{
    private readonly BarFeed _feed = new(new AppClock(TimeSpan.Zero));
    private readonly List<FakeBar> _bars = [];
    private readonly List<string> _news = [];
    private readonly BarKeeper _keeper;
    private Task _opening = Task.CompletedTask;

    public BarKeeperTests() => _keeper = new BarKeeper(_feed, this, async mode =>
    {
        await _opening;
        lock (_bars) _bars.Add(new FakeBar(mode?.Mode ?? RecognitionMode.Command));
        return _bars[^1];
    });

    void IBarOwner.OnBarChanged() { lock (_news) _news.Add(_keeper.IsShown ? "shown" : "hidden"); }
    void IBarOwner.OnBarClosed() { lock (_news) _news.Add("closed by the user"); }
    void IBarOwner.OnBarCameBack() { lock (_news) _news.Add("came back"); }
    void IBarOwner.Print(string line) { lock (_news) _news.Add(line); }
    public bool IsStopping { get; set; }

    private BarState Shown => _bars[^1].State;

    [Fact]
    public async Task A_new_bar_has_the_mode_and_state_of_that_moment()
    {
        await _keeper.ShowAsync();
        _feed.ModeChanged(Mode.Command, chosen: false);
        _keeper.Hide();
        Assert.False(_keeper.IsShown);

        _feed.Speech(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Capturing, "Mic", null, null)));
        _feed.Speech(new ActivationChanged(MonoClock.Now, TalkKeyHeld: false, HandsFree: true, Muted: false, RecognitionMode.Dictation, GateOpen: true));
        _feed.ModeChanged(Mode.Dictation, chosen: true);
        await _keeper.ShowAsync();
        Assert.Equal((RecognitionMode.Dictation, false, true, MicState.Listening), (Shown.Mode, Shown.FollowsFocus, Shown.HandsFree, Shown.Mic));
        Assert.Equal(RecognitionMode.Dictation, _bars[^1].StartMode); // also before the first event reaches it

        _keeper.Hide();
        _feed.ModeChanged(Mode.Sleep, chosen: false);
        await _keeper.ShowAsync();
        Assert.Equal(MicState.Sleeping, Shown.Mic);
        // It makes no sound and says nothing: nothing has just happened.
        Assert.Empty(_bars[^1].Cues);
        Assert.Equal(3, _bars.Count);
    }

    /// <summary>Sounds on or off: his bar only reads that when it opens.</summary>
    [Fact]
    public async Task Another_bar_takes_its_place_with_the_state_of_that_moment()
    {
        _keeper.Renew(); // there is none
        await _keeper.ShowAsync();
        _feed.ModeChanged(Mode.Dictation, chosen: true);
        _keeper.Renew();
        Assert.True(_keeper.IsShown);
        await _keeper.ShowAsync();
        Assert.Equal((2, RecognitionMode.Dictation), (_bars.Count, Shown.Mode));
        Assert.True(_bars[0].Closed.IsCompleted);
        Assert.Equal(["shown"], _news); // for the user nothing has changed

        _keeper.Hide();
        _keeper.Renew(); // it stays hidden
        Assert.False(_keeper.IsShown);
        Assert.Equal(2, _bars.Count);
    }

    [Fact]
    public async Task Nothing_goes_to_the_bar_that_was_hidden()
    {
        await _keeper.ShowAsync();
        var old = _bars[0];
        _keeper.Hide();
        await old.Closed.WaitAsync(TimeSpan.FromSeconds(5));
        var before = old.Posted;
        _feed.ModeChanged(Mode.Dictation, chosen: true);
        await _keeper.ShowAsync();
        _feed.Notice(1, "Hello");
        Assert.Equal(before, old.Posted);
        Assert.Equal("Hello", Shown.Hint!.Text);
        Assert.DoesNotContain("closed by the user", _news); // that was us
        await _keeper.ShowAsync(); // it is there already
        Assert.Equal(2, _bars.Count);
    }

    [Fact]
    public async Task A_question_brings_the_bar_back_and_it_stays()
    {
        await _keeper.ShowAsync();
        _bars[0].Close(); // with its ✕
        await Until(() => _news.Contains("closed by the user"));
        Assert.False(_keeper.IsShown);

        using var bus = Ask();
        await Until(() => _bars.Count == 2 && Shown.Hint is not null); // the mode can come first
        Assert.Equal((NoticeKind.Question, "Close window? Say yes or no."), (Shown.Hint!.Kind, Shown.Hint.Text));
        Assert.InRange(Shown.QuestionLeft.TotalSeconds, 5, 10.01);
        Assert.Contains("came back", _news);

        // Answered: the question goes, the bar stays.
        await bus.Confirm();
        Assert.Equal((null, "Close window"), (Shown.Hint, Shown.Result!.Text));
        Assert.True(_keeper.IsShown);
    }

    [Fact]
    public async Task A_question_that_still_waits_is_on_a_new_bar_with_the_time_it_has_left()
    {
        await _keeper.ShowAsync();
        using var bus = Ask();
        _keeper.Hide();
        await Task.Delay(300);
        await _keeper.ShowAsync();
        Assert.Equal(NoticeKind.Question, Shown.Hint!.Kind);
        Assert.InRange(Shown.QuestionLeft.TotalSeconds, 5, 9.75);
        Assert.NotNull(Shown.Now); // the step it is about
    }

    [Fact]
    public async Task What_was_not_done_brings_the_bar_back_and_what_went_well_does_not()
    {
        // The bar has never been shown here: as when the user has hidden it before.
        _feed.Notice(1, "Hands-free is off.");
        _feed.ModeChanged(Mode.Dictation, chosen: true);
        Plan(1, PlanOutcome.Succeeded, null);
        Plan(2, PlanOutcome.Cancelled, "Stopped");
        Plan(3, PlanOutcome.Failed, BarFeed.NotCaught);
        await Task.Delay(50);
        Assert.Empty(_bars);

        _feed.Warn(4, "Not run: Chrome is still in front.");
        await Until(() => _bars.Count == 1 && Shown.Hint is not null); // the mode comes first
        Assert.Equal("Not run: Chrome is still in front.", Shown.Hint!.Text);

        _keeper.Hide();
        Plan(5, PlanOutcome.Failed, "Click Send: not found");
        await Until(() => _bars.Count == 2 && Shown.Result is not null);
        Assert.Equal((ResultKind.Failure, "Click Send: not found"), (Shown.Result!.Kind, Shown.Result.Text));
    }

    [Fact]
    public async Task What_happens_while_it_opens_is_not_lost()
    {
        var there = new TaskCompletionSource();
        _opening = there.Task;
        var opening = _keeper.ShowAsync();
        Assert.True(_keeper.IsShown);
        _feed.ModeChanged(Mode.Sleep, chosen: false);
        _feed.Warn(1, "Something");
        there.SetResult();
        await opening;
        Assert.Equal((RecognitionMode.Sleep, "Something"), (Shown.Mode, Shown.Hint!.Text));
    }

    [Fact]
    public async Task Hidden_before_it_was_there_it_never_appears()
    {
        var there = new TaskCompletionSource();
        _opening = there.Task;
        var opening = _keeper.ShowAsync();
        _keeper.Hide();
        there.SetResult();
        await opening;
        Assert.True(_bars[0].Closed.IsCompleted);
        Assert.False(_keeper.IsShown);
        await _keeper.ShowAsync();
        Assert.Equal(2, _bars.Count);
        Assert.False(_bars[1].Closed.IsCompleted);
    }

    [Fact]
    public async Task While_everything_stops_no_bar_comes_back()
    {
        IsStopping = true;
        _feed.Warn(1, "The language model stopped answering.");
        IsStopping = false;
        await _keeper.ShowAsync();
        await _keeper.DisposeAsync();
        _feed.Warn(1, "Late");
        await _keeper.ShowAsync();
        Assert.True(Assert.Single(_bars).Closed.IsCompleted);
    }

    [Fact]
    public async Task A_bar_that_can_not_open_is_said_and_can_be_tried_again()
    {
        _opening = Task.FromException(new InvalidOperationException("no screen"));
        await _keeper.ShowAsync();
        Assert.False(_keeper.IsShown);
        Assert.Contains("  Block 11: the bar did not open (InvalidOperationException: no screen); carrying on without it.", _news);
        _opening = Task.CompletedTask;
        await _keeper.ShowAsync();
        Assert.True(_keeper.IsShown);
    }

    [Fact]
    public async Task The_engine_shows_and_hides_it_and_tells_when_the_user_closes_it()
    {
        VoiceEngine engine = null!;
        var bars = new List<FakeBar>();
        var closed = 0;
        engine = new VoiceEngine(new VoiceOptions(), new EngineHost { Print = _ => { } }, async (_, started, _) =>
        {
            await engine.UseBarAsync(started.Add("bar", new BarKeeper(_feed, engine, mode =>
            {
                bars.Add(new FakeBar(RecognitionMode.Command));
                return Task.FromResult<IBarWindow>(bars[^1]);
            })));
            return null;
        });
        engine.BarClosed += () => closed++;
        engine.ShowBar(false); // before the start
        await engine.StartAsync();
        Assert.False(engine.BarShown);
        engine.ShowBar(true);
        await Until(() => bars.Count == 1);
        Assert.True(engine.BarShown);

        bars[0].Close();
        await Until(() => closed == 1);
        Assert.Equal((EngineState.Ready, false), (engine.State, engine.BarShown));
        engine.ShowBar(true);
        await Until(() => bars.Count == 2);
        await engine.DisposeAsync();
        Assert.Equal((false, 1, true), (engine.BarShown, closed, bars[1].Closed.IsCompleted));
        Assert.Empty(engine.WhatCanISay());
    }

    /// <summary>Block 9 asks before it closes a window; the answer never comes from here.</summary>
    private IntentBus Ask()
    {
        var bus = new IntentBus(new Asks(), new SystemClock());
        _feed.Watch(bus);
        bus.Publish(VoiceSession.Pressed(IntentAction.CloseWindow, [], 7, 1, 0)).Wait();
        return bus;
    }

    private void Plan(int id, PlanOutcome outcome, string? message)
    {
        // As the feed sends them for one command (BarFeed.Started and Finished).
        var status = outcome switch { PlanOutcome.Succeeded => StepStatus.Succeeded, PlanOutcome.Failed => StepStatus.Failed, _ => StepStatus.Cancelled };
        foreach (var e in (SpeechEvent[])
        [
            new PlanQueued(MonoClock.Now, id, id, [new PlanStepInfo(0, StepKind.Command, "Click Send", "invoke")], false), new StepStarted(MonoClock.Now, id, 0),
            new StepFinished(MonoClock.Now, id, 0, status, message), new PlanFinished(MonoClock.Now, id, outcome, message),
        ]) _feed.Speech(e);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var watch = Stopwatch.StartNew(); !done(); await Task.Delay(5)) Assert.True(watch.ElapsedMilliseconds < 5000, "it did not happen within 5 s");
    }

    /// <summary>A Block 9 that asks first, whatever it gets, and does it after a yes.</summary>
    private sealed class Asks : IIntentRunner
    {
        public event Action<ActionResult>? ResultReady;

        public Intent? Pending { get; private set; }

        public Task<ActionResult> Run(Intent intent)
        {
            Pending = intent;
            return Task.FromResult(Result(ActionStatus.NeedsConfirm, new SayMessage(SayKeys.ConfirmAsk, [])));
        }

        public Task<ActionResult> Confirm() => Task.FromResult(Result(ActionStatus.Done, null));

        public ActionResult? Reject() => Result(ActionStatus.Dropped, null);

        private ActionResult Result(ActionStatus status, SayMessage? say)
        {
            var intent = Pending!;
            var result = new ActionResult
            {
                TMs = 0, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action, Target = null, Status = status, Verified = null,
                Method = ExecMethod.None, StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = say, Undo = null, ExecMs = 0, VerifyMs = 0,
            };
            ResultReady?.Invoke(result);
            return result;
        }
    }

    private sealed class FakeBar(RecognitionMode mode) : IBarWindow
    {
        private readonly FeedbackModel _model = new(null, mode);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public RecognitionMode StartMode => mode;

        public int Posted { get; private set; }

        public List<FeedbackCue> Cues { get; } = [];

        public BarState State
        {
            get
            {
                lock (_model) return _model.Snapshot(MonoClock.Now);
            }
        }

        public Task Closed => _closed.Task;

        public void Post(SpeechEvent e)
        {
            lock (_model)
            {
                Posted++;
                Cues.AddRange(_model.Apply(e, MonoClock.Now));
            }
        }

        public void Close() => _closed.TrySetResult();

        public ValueTask DisposeAsync()
        {
            Close();
            return ValueTask.CompletedTask;
        }
    }
}
