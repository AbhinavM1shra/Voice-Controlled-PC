using NUnit.Framework;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;

namespace VoicePc.Tests;

[TestFixture]
public class FeedbackModelTests
{
    private FeedbackModel model = null!;
    private TimeSpan now;
    private List<FeedbackCue> cues = null!;

    [SetUp]
    public void SetUp()
    {
        model = new FeedbackModel(new FeedbackOptions { TalkKeyName = "Right Shift" });
        now = TimeSpan.FromSeconds(1000);
        cues = [];
        Apply(new RoutingModeChanged(now, RecognitionMode.Command, ModePolicy.Auto, RecognitionMode.Command, "start"));
        Apply(new CaptureStatusChanged(now, new CaptureStatus(MicrophoneState.Capturing, "Microphone Array", "16000 Hz", null)));
        Apply(new ActivationChanged(now, false, false, false, RecognitionMode.Command, false));
        cues.Clear();
    }

    private void Apply(params SpeechEvent[] events)
    {
        foreach (var e in events)
        {
            cues.AddRange(model.Apply(e, now));
        }
    }

    private BarState State => model.Snapshot(now);

    private void Advance(double seconds)
    {
        now += TimeSpan.FromSeconds(seconds);
        model.Tick(now);
    }

    /// <summary>One utterance from start to routing decision, as the pipeline delivers it.</summary>
    private void Speak(RecognitionMode mode, string final, Func<long, RouteEvent> route, string[]? partials = null, float confidence = 0.95f)
    {
        var segment = TestSpeech.Segment(mode);
        Apply(new UtteranceStarted(now, segment.Id, 1, segment.StartTime, segment.SpeechStart, segment.PauseBefore,
            ActivationTrigger.HandsFree, false, segment.Mode, false));
        foreach (string p in partials ?? [])
        {
            Apply(new TranscriptPartial(now, segment.Id, p, TimeSpan.FromSeconds(1)));
        }
        Apply(new UtteranceEnded(now, segment));
        RouteFinal(TestSpeech.Final(final, segment, confidence), route(segment.Id));
    }

    private void RouteFinal(TranscriptFinal transcript, params RouteEvent[] routed)
    {
        Apply(transcript);
        Apply(routed);
        Apply(new UtteranceRouted(now, transcript.Segment.Id, transcript.Transcript.Text, routed));
    }

    private CommandRoute Command(long id, string words, string command, string app) =>
        new(now, id, words, RecognitionMode.Command, RouteReason.CommandChain, words.ToLowerInvariant(),
            new CommandMatch(command, PhraseTarget.Command, words, new Dictionary<string, string> { ["app"] = app }), 0.95f);

    /// <summary>"new line" dictated without a pause before it: typed, with a hint.</summary>
    private void DictateNewLineWithoutPausing() =>
        Speak(RecognitionMode.Dictation, "new line", id => new DictationTextRoute(now, id, "new line", RecognitionMode.Dictation, RouteReason.NotIsolated));

    private static PlanQueued Plan(long planId, long utterance, params string[] titles) =>
        new(TimeSpan.Zero, planId, utterance, titles.Select((t, i) => new PlanStepInfo(i, StepKind.Command, t, "test")).ToArray(), Preview: false);

    // ---- Caption ----

    [Test]
    public void TheCaptionGoesFromLiveToRecognisingToFinalWithItsCommandsMarked()
    {
        var segment = TestSpeech.Segment(RecognitionMode.Command);
        Apply(new UtteranceStarted(now, segment.Id, 1, segment.StartTime, segment.SpeechStart, segment.PauseBefore,
            ActivationTrigger.PushToTalk, false, RecognitionMode.Command, false));
        Assert.That(State.Mic, Is.EqualTo(MicState.Hearing));
        Assert.That(State.Caption.Kind, Is.EqualTo(CaptionKind.Live));

        Apply(new TranscriptPartial(now, segment.Id, "open gro", TimeSpan.FromSeconds(0.8)));
        Assert.That(State.Caption.Text, Is.EqualTo("open gro"));

        Apply(new UtteranceEnded(now, segment));
        Assert.That(State.Caption.Kind, Is.EqualTo(CaptionKind.Recognising));
        Assert.That(State.Caption.Text, Is.EqualTo("open gro"), "the partial stays until the final arrives");

        RouteFinal(TestSpeech.Final("Open Chrome, close edge.", segment),
            Command(segment.Id, "Open Chrome", "open_app", "chrome"), Command(segment.Id, "close edge", "close_app", "edge"));
        var caption = State.Caption;
        Assert.That(caption.Kind, Is.EqualTo(CaptionKind.Final));
        Assert.That(caption.Text, Is.EqualTo("Open Chrome, close edge."));
        Assert.That(caption.Parts.Select(p => (p.Text, p.Kind)).ToArray(),
            Is.EqualTo(new[] { ("Open Chrome", PartKind.Command), ("Close edge", PartKind.Command) }));
        Assert.That(caption.Decision!.Label, Is.EqualTo("2 commands"));
    }

    [Test]
    public void AFinalForAnOlderUtteranceDoesNotReplaceTheLiveCaption()
    {
        var first = TestSpeech.Segment(RecognitionMode.Dictation);
        var second = TestSpeech.Segment(RecognitionMode.Dictation);
        Apply(new UtteranceStarted(now, first.Id, 1, first.StartTime, first.SpeechStart, first.PauseBefore, ActivationTrigger.HandsFree, false, RecognitionMode.Dictation, false));
        Apply(new UtteranceEnded(now, first));
        Apply(new UtteranceStarted(now, second.Id, 1, second.StartTime, second.SpeechStart, second.PauseBefore, ActivationTrigger.HandsFree, false, RecognitionMode.Dictation, false));
        Apply(new TranscriptPartial(now, second.Id, "and then", TimeSpan.FromSeconds(0.5)));

        RouteFinal(TestSpeech.Final("We meet at ten.", first),
            new DictationTextRoute(now, first.Id, "We meet at ten.", RecognitionMode.Dictation, RouteReason.Dictation));

        Assert.That(State.Caption.Kind, Is.EqualTo(CaptionKind.Live));
        Assert.That(State.Caption.Text, Is.EqualTo("and then"));
        Assert.That(State.History[0].Heard, Is.EqualTo("We meet at ten."));
    }

    [Test]
    public void TheFinalCaptionResultAndHintExpire()
    {
        DictateNewLineWithoutPausing();
        Apply(Plan(1, 99, "Open Notepad"), new StepStarted(now, 1, 0), new StepFinished(now, 1, 0, StepStatus.Succeeded, "Opened Notepad"),
            new PlanFinished(now, 1, PlanOutcome.Succeeded, "Opened Notepad"));
        Assert.That(State.Caption.Kind, Is.EqualTo(CaptionKind.Final));
        Assert.That(State.Result, Is.Not.Null);
        Assert.That(State.Hint, Is.Not.Null);

        Advance(6.5);
        Assert.That(State.Caption.Kind, Is.EqualTo(CaptionKind.Idle));
        Assert.That(State.Result, Is.Null);
        Assert.That(State.Hint, Is.Not.Null, "hints stay a little longer");
        Advance(2);
        Assert.That(State.Hint, Is.Null);
    }

    [Test]
    public void NothingRecognisedLeavesTheCaptionIdleWithAHint()
    {
        Speak(RecognitionMode.Command, "", id => new IgnoredRoute(now, id, "", RecognitionMode.Command, RouteReason.Empty, "nothing recognised"), partials: ["owner of"]);
        Assert.That(State.Caption.Kind, Is.EqualTo(CaptionKind.Idle));
        Assert.That(State.Hint!.Text, Is.EqualTo("Didn't catch that. Try again."));
        Assert.That(State.History, Is.Empty);
    }

    // ---- Decisions and hints ----

    [Test]
    public void ACommandPhraseDictatedWithoutPausesIsExplained()
    {
        DictateNewLineWithoutPausing();
        Assert.That(State.Caption.Decision!.Kind, Is.EqualTo(DecisionKind.Text));
        Assert.That(State.Hint!.Kind, Is.EqualTo(NoticeKind.Hint));
        Assert.That(State.Hint.Text, Does.Contain("pause before and after"));
    }

    [Test]
    public void TextAndCommandsInOneUtteranceAreShownAsParts()
    {
        var text1 = new DictationTextRoute(now, 9, "review the budget", RecognitionMode.Dictation, RouteReason.Dictation);
        var next = new DictationCommandRoute(now, 9, "next item", RecognitionMode.Dictation, RouteReason.IsolatedExactPhrase,
            new CommandMatch("list_next", PhraseTarget.Dictation, "next item", new Dictionary<string, string>()));
        var text2 = new DictationTextRoute(now, 9, "book the venue", RecognitionMode.Dictation, RouteReason.Dictation);
        var segment = TestSpeech.Segment(RecognitionMode.Dictation) with { Id = 9 };
        Apply(TestSpeech.Final("review the budget next item book the venue", segment), text1, next, text2,
            new UtteranceRouted(now, 9, "review the budget next item book the venue", [text1, next, text2]));

        Assert.That(State.Caption.Parts.Select(p => p.Kind).ToArray(), Is.EqualTo(new[] { PartKind.Text, PartKind.Command, PartKind.Text }));
        Assert.That(State.Caption.Decision!.Label, Is.EqualTo("Text + 1 command"));
    }

    [Test]
    public void AnUnknownCommandSaidUnclearlyAsksToTryAgain()
    {
        Speak(RecognitionMode.Command, "No, but too.",
            id => new CommandRoute(now, id, "No, but too.", RecognitionMode.Command, RouteReason.CommandMode, "no but too", null, 0.24f), confidence: 0.24f);
        Assert.That(State.Caption.Decision!.Kind, Is.EqualTo(DecisionKind.UnknownCommand));
        Assert.That(State.Hint!.Text, Is.EqualTo("Didn't catch that clearly. Try again."));
    }

    [Test]
    public void FillerIsIgnoredAndSaysSo()
    {
        Speak(RecognitionMode.Command, "Mm-hmm.", id => new IgnoredRoute(now, id, "Mm-hmm.", RecognitionMode.Command, RouteReason.Filler, "only filler words"));
        Assert.That(State.Caption.Decision!.Kind, Is.EqualTo(DecisionKind.Ignored));
        Assert.That(State.History[0].Outcome, Does.StartWith("Ignored"));
    }

    // ---- Now / Next ----

    [Test]
    public void NowAndNextFollowTheStepsAcrossPlans()
    {
        Apply(Plan(1, 10, "Open Chrome", "Close Edge"), Plan(2, 11, "Scroll down"), Plan(3, 12, "Go back"));
        Assert.That(State.Now!.Title, Is.EqualTo("Open Chrome"));
        Assert.That(State.Now.Status, Is.EqualTo(StepStatus.Pending));
        Assert.That(State.Next!.Title, Is.EqualTo("Close Edge"));
        Assert.That(State.MoreQueued, Is.EqualTo(2));
        Assert.That(State.CanStop, Is.True);

        Apply(new StepStarted(now, 1, 0));
        Assert.That(State.Now!.Status, Is.EqualTo(StepStatus.Running));
        Assert.That(State.Now.Number, Is.EqualTo(1));
        Assert.That(State.Now.Of, Is.EqualTo(2));

        Apply(new StepFinished(now, 1, 0, StepStatus.Succeeded, null), new StepStarted(now, 1, 1));
        Assert.That(State.Now!.Title, Is.EqualTo("Close Edge"));
        Assert.That(State.Next!.Title, Is.EqualTo("Scroll down"), "the next plan's first step comes next");
        Assert.That(State.MoreQueued, Is.EqualTo(1));

        Apply(new StepFinished(now, 1, 1, StepStatus.Succeeded, null), new PlanFinished(now, 1, PlanOutcome.Succeeded, null));
        Assert.That(State.Result!.Text, Is.EqualTo("Done: 2 steps"));
        Assert.That(State.Now!.Title, Is.EqualTo("Scroll down"));
    }

    [Test]
    public void PlainDictationDoesNotUseTheQueue()
    {
        Apply(new PlanQueued(now, 5, 20, [new PlanStepInfo(0, StepKind.Text, "Type “hello”", null)], Preview: true));
        Assert.That(State.Now, Is.Null);
        Apply(new StepStarted(now, 5, 0), new StepFinished(now, 5, 0, StepStatus.Previewed, null), new PlanFinished(now, 5, PlanOutcome.Previewed, null));
        Assert.That(State.Result, Is.Null, "the caption already shows dictated text");
        Assert.That(State.Preview, Is.True);
    }

    [Test]
    public void AFailedStepShowsWhyAndWhatToDo()
    {
        Apply(Plan(1, 10, "Open Note R", "Scroll down"), new StepStarted(now, 1, 0));
        Apply(new StepFinished(now, 1, 0, StepStatus.Failed, "No app called “note r” found", "Say the app's name as the Start menu shows it"),
            new StepFinished(now, 1, 1, StepStatus.Skipped, null), new PlanFinished(now, 1, PlanOutcome.Failed, "No app called “note r” found"));
        Assert.That(State.Result!.Kind, Is.EqualTo(ResultKind.Failure));
        Assert.That(State.Result.Text, Is.EqualTo("No app called “note r” found"));
        Assert.That(State.Hint!.Text, Is.EqualTo("Say the app's name as the Start menu shows it"));
        Assert.That(cues.Count(c => c.Earcon == Earcon.Error), Is.EqualTo(1));
        Assert.That(cues.Single(c => c.Earcon == Earcon.Error).Important, Is.True);
    }

    [Test]
    public void APhraseThatIsNoCommandIsReportedQuietly()
    {
        // Command mode hears side remarks too ("Okay.", "Mm-hmm, used it."): say so, but without an error sound.
        Apply(new PlanQueued(now, 4, 30, [new PlanStepInfo(0, StepKind.Command, "Okay", null)], Preview: true), new StepStarted(now, 4, 0));
        Apply(new StepFinished(now, 4, 0, StepStatus.Failed, "Not a command I know: “Okay”", "Say “what can I say” to see the commands"),
            new PlanFinished(now, 4, PlanOutcome.Failed, "Not a command I know: “Okay”"));
        Assert.That(State.Result!.Kind, Is.EqualTo(ResultKind.Info));
        Assert.That(State.Result.Text, Is.EqualTo("Not a command I know: “Okay”"));
        Assert.That(cues.Any(c => c.Earcon == Earcon.Error), Is.False);
        Assert.That(cues.Any(c => c.Announcement == "Not a command I know: “Okay”" && !c.Important), Is.True);
    }

    [Test]
    public void StopClosesHelpAndSaysStopped()
    {
        var help = new CommandRoute(now, 3, "What can I say?", RecognitionMode.Command, RouteReason.CommandMode, "what can i say",
            new CommandMatch("what_can_i_say", PhraseTarget.Command, "what can i say", new Dictionary<string, string>()), 0.9f);
        Apply(help);
        Assert.That(State.HelpVisible, Is.True);
        Apply(new ControlRoute(now, 0, "(Esc)", RecognitionMode.Command, RouteReason.CommandMode, ControlAction.Stop, null));
        Assert.That(State.HelpVisible, Is.False);
        Assert.That(State.Result!.Kind, Is.EqualTo(ResultKind.Cancelled));
        Assert.That(cues.Any(c => c.Announcement == "Stopped"), Is.True);
    }

    // ---- Microphone, modes, cues ----

    [Test]
    public void TheMicrophoneButtonFollowsCaptureAndTheGate()
    {
        var fresh = new FeedbackModel();
        Assert.That(fresh.Snapshot(now).Mic, Is.EqualTo(MicState.Starting));

        Assert.That(State.Mic, Is.EqualTo(MicState.Ready));
        Assert.That(State.IdleText, Does.Contain("Hold Right Shift"));
        Apply(new ActivationChanged(now, true, false, false, RecognitionMode.Command, true));
        Assert.That(State.Mic, Is.EqualTo(MicState.Listening));
        Assert.That(State.IdleText, Does.Contain("say a command"));

        Apply(new CaptureStatusChanged(now, new CaptureStatus(MicrophoneState.AccessDenied, null, null, "Windows blocked the microphone.")));
        Assert.That(State.Mic, Is.EqualTo(MicState.Problem));
        Assert.That(State.Problem, Is.EqualTo("No access to the microphone"));
        Assert.That(State.Hint!.Text, Is.EqualTo("Windows blocked the microphone."));
        Assert.That(cues.Last().Earcon, Is.EqualTo(Earcon.Error));

        Apply(new CaptureStatusChanged(now, new CaptureStatus(MicrophoneState.Capturing, "Microphone Array", "16000 Hz", null)));
        Assert.That(State.Problem, Is.Null);
        Assert.That(cues.Last().Announcement, Is.EqualTo("Microphone ready"));
    }

    [Test]
    public void AShortMuteDoesNotFlickerTheMicrophone()
    {
        Apply(new ActivationChanged(now, false, true, false, RecognitionMode.Command, true));
        Apply(new ActivationChanged(now, false, true, true, RecognitionMode.Command, false));
        Advance(0.3);
        Assert.That(State.Mic, Is.EqualTo(MicState.Listening));
        Advance(0.4);
        Assert.That(State.Mic, Is.EqualTo(MicState.Muted));
    }

    [Test]
    public void HandsFreeAndSleepPlayEarconsOnceEach()
    {
        Apply(new ActivationChanged(now, false, true, false, RecognitionMode.Command, true));
        Assert.That(cues.Single().Earcon, Is.EqualTo(Earcon.ListeningOn));
        Advance(2);
        Apply(new ActivationChanged(now, false, false, false, RecognitionMode.Command, false));
        Assert.That(cues.Last().Earcon, Is.EqualTo(Earcon.ListeningOff));

        Advance(2);
        Apply(new RoutingModeChanged(now, RecognitionMode.Sleep, ModePolicy.Auto, RecognitionMode.Command, "go to sleep"));
        Assert.That(State.Mic, Is.EqualTo(MicState.Sleeping));
        Assert.That(State.IdleText, Does.Contain("wake up"));
        Assert.That(cues.Last().Earcon, Is.EqualTo(Earcon.ListeningOff));

        Advance(2);
        cues.Clear();
        // "start listening" while asleep: the router wakes up, then Layer 2 reports hands-free on.
        Apply(new RoutingModeChanged(now, RecognitionMode.Command, ModePolicy.Auto, RecognitionMode.Command, "start listening"));
        Apply(new ActivationChanged(now, false, true, false, RecognitionMode.Command, true));
        Assert.That(cues.Count(c => c.Earcon == Earcon.ListeningOn), Is.EqualTo(1));
        Assert.That(cues.Count(c => c.Earcon == Earcon.ListeningOff), Is.EqualTo(0));
    }

    [Test]
    public void OnlyModeChangesTheUserAskedForAreAnnounced()
    {
        Apply(new RoutingModeChanged(now, RecognitionMode.Dictation, ModePolicy.Auto, RecognitionMode.Dictation, "focus in a text field"));
        Assert.That(cues, Is.Empty);
        Assert.That(State.ModeLabel, Is.EqualTo("Dictation"));
        Assert.That(State.FollowsFocus, Is.True);

        Apply(new RoutingModeChanged(now, RecognitionMode.Command, ModePolicy.Manual, RecognitionMode.Command, "command mode"));
        Assert.That(cues.Single().Announcement, Is.EqualTo("Command mode"));
        Assert.That(State.FollowsFocus, Is.False);
    }

    [Test]
    public void SpellingShowsTheLettersSoFar()
    {
        Apply(new RoutingModeChanged(now, RecognitionMode.Spelling, ModePolicy.Auto, RecognitionMode.Dictation, "spelling"));
        Assert.That(State.Spelling, Is.EqualTo(""));
        Assert.That(State.Hint!.Text, Does.StartWith("Spelling:"));
        Apply(new SpellingRoute(now, 1, "alpha bravo", RecognitionMode.Spelling, RouteReason.Spelling, SpellingAction.Characters, "ab"));
        Apply(new SpellingRoute(now, 2, "cap charlie", RecognitionMode.Spelling, RouteReason.Spelling, SpellingAction.Characters, "C"));
        Assert.That(State.Spelling, Is.EqualTo("abC"));
        Apply(new SpellingRoute(now, 3, "backspace", RecognitionMode.Spelling, RouteReason.Spelling, SpellingAction.Backspace, "1"));
        Assert.That(State.Spelling, Is.EqualTo("ab"));
        Apply(new SpellingRoute(now, 4, "done", RecognitionMode.Spelling, RouteReason.Spelling, SpellingAction.Done, ""),
            new RoutingModeChanged(now, RecognitionMode.Dictation, ModePolicy.Auto, RecognitionMode.Dictation, "done"));
        Assert.That(State.Spelling, Is.Null);
        Assert.That(State.Result!.Text, Is.EqualTo("Spelled “ab”"));
    }

    [Test]
    public void QuestionsAndErrorsFromOtherLayersAreAnnouncedFirst()
    {
        Apply(new UserNotice(now, NoticeKind.Question, "Say “confirm” to close without saving"));
        Assert.That(State.Hint!.Kind, Is.EqualTo(NoticeKind.Question));
        Assert.That(cues.Single().Earcon, Is.EqualTo(Earcon.Attention));
        Assert.That(cues.Single().Important, Is.True);
        Advance(10);
        Assert.That(State.Hint, Is.Not.Null, "a question waits longer than a hint");
    }

    [Test]
    public void AQuestionCountsDownItsAnswerWindow()
    {
        Apply(new UserNotice(now, NoticeKind.Question, "Close window? Say yes or no.") { Duration = TimeSpan.FromSeconds(10) });
        Assert.That(State.QuestionHold, Is.EqualTo(TimeSpan.FromSeconds(10)));
        Advance(4);
        Assert.That(State.QuestionLeft, Is.EqualTo(TimeSpan.FromSeconds(6)));
        Advance(7);
        Assert.That(State.Hint, Is.Null);
        Assert.That(State.QuestionLeft, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void AQuestionAnsweredFromTheBarComesDownAtOnce()
    {
        Assert.That(model.DismissQuestion(), Is.False, "nothing is asking");
        Apply(new UserNotice(now, NoticeKind.Question, "Close window? Say yes or no.") { Duration = TimeSpan.FromSeconds(10) });
        Assert.That(model.DismissQuestion(), Is.True);
        Assert.That(State.Hint, Is.Null);
        Assert.That(State.QuestionHold, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void AQuestionComesDownWhenThePlanItAskedAboutFinishes()
    {
        Apply(Plan(5, 9, "Close window"), new StepStarted(now, 5, 0));
        Apply(new UserNotice(now, NoticeKind.Question, "Close window? Say yes or no.") { UtteranceId = 9, Duration = TimeSpan.FromSeconds(10) });
        Apply(new StepFinished(now, 5, 0, StepStatus.Succeeded, null), new PlanFinished(now, 5, PlanOutcome.Succeeded, null));
        Assert.That(State.Hint, Is.Null, "answered by voice: the result shows instead");
        Assert.That(State.Result, Is.Not.Null);
    }

    [Test]
    public void AnotherPlanFinishingLeavesTheQuestionUp()
    {
        Apply(Plan(4, 8, "Scroll down"), Plan(5, 9, "Close window"));
        Apply(new UserNotice(now, NoticeKind.Question, "Close window? Say yes or no.") { UtteranceId = 9, Duration = TimeSpan.FromSeconds(10) });
        Apply(new PlanFinished(now, 4, PlanOutcome.Succeeded, null));
        Assert.That(State.Hint!.Kind, Is.EqualTo(NoticeKind.Question));
    }

    // ---- A muted microphone (8 Dec) ----

    private static CaptureStatus Capturing(bool muted) => new(MicrophoneState.Capturing, "Microphone Array", "16000 Hz", null, DeviceMuted: muted);

    /// <summary>Ten level events a second, as Layer 2 sends them, for <paramref name="seconds"/>.</summary>
    private void Levels(double seconds, float dbfs, bool gateOpen)
    {
        for (int i = 0; i < (int)Math.Round(seconds * 10); i++)
        {
            Advance(0.1);
            Apply(new InputLevel(now, dbfs, -50, gateOpen, Speech: false));
        }
    }

    private static ListeningEnded Hold(double seconds, bool silent, int utterances = 0) =>
        new(TimeSpan.Zero, 1, ActivationTrigger.PushToTalk, TimeSpan.Zero, TimeSpan.FromSeconds(seconds), SegmentEndReason.Released,
            utterances, Frames: 40, SpeechFrames: 0, SilentFrames: silent ? 40 : 0, PeakDbfs: silent ? -120 : -45, LevelDbfs: silent ? -120 : -52);

    [Test]
    public void AMicrophoneMutedInWindowsIsShownAndAnnounced()
    {
        Apply(new CaptureStatusChanged(now, Capturing(muted: true)));
        Assert.That(State.Mic, Is.EqualTo(MicState.MutedInWindows));
        Assert.That(State.MicLabel, Is.EqualTo("Microphone muted"));
        Assert.That(State.IdleText, Does.Contain("mic-mute key"));
        Assert.That(cues.Single().Announcement, Is.EqualTo("Microphone muted"));
        Assert.That(cues.Single().Earcon, Is.EqualTo(Earcon.None)); // the user did it; Windows shows its own sign

        cues.Clear();
        Apply(new CaptureStatusChanged(now, Capturing(muted: false)));
        Assert.That(State.Mic, Is.EqualTo(MicState.Ready));
        Assert.That(cues.Single().Announcement, Is.EqualTo("Microphone on"));
    }

    [Test]
    public void TalkingWhileMutedSaysSoInsteadOfListening()
    {
        Apply(new CaptureStatusChanged(now, Capturing(muted: true)));
        cues.Clear();

        Apply(new ActivationChanged(now, true, false, false, RecognitionMode.Command, true)); // talk key
        Assert.That(State.Mic, Is.EqualTo(MicState.MutedInWindows));
        Assert.That(State.Hint, Is.EqualTo(new HintView(NoticeKind.Warning, FeedbackModel.MutedText)));
        Assert.That(cues.Single().Earcon, Is.EqualTo(Earcon.Error));
        Assert.That(cues.Single().Important, Is.True);

        // Silent levels while muted add nothing: the muted state already says why.
        cues.Clear();
        Levels(2, -120, gateOpen: true);
        Assert.That(cues, Is.Empty);
        Apply(new ActivationChanged(now, false, false, false, RecognitionMode.Command, false));

        // Double-tap for hands-free while muted: the warning, not the "listening" chime.
        Advance(2);
        cues.Clear();
        Apply(new ActivationChanged(now, false, true, false, RecognitionMode.Command, true));
        Assert.That(cues.Single().Earcon, Is.EqualTo(Earcon.Error));

        // Unmuting takes the warning away.
        Apply(new CaptureStatusChanged(now, Capturing(muted: false)));
        Assert.That(State.Hint, Is.Null);
        Assert.That(State.Mic, Is.EqualTo(MicState.Listening));
    }

    [Test]
    public void ListeningToSilenceWarnsOnceAndClearsWhenSoundReturns()
    {
        Apply(new ActivationChanged(now, false, true, false, RecognitionMode.Command, true));
        cues.Clear();

        Levels(0.9, -120, gateOpen: true);
        Assert.That(cues, Is.Empty);
        Levels(0.2, -120, gateOpen: true); // past one second of nothing at all
        Assert.That(State.Hint, Is.EqualTo(new HintView(NoticeKind.Warning, FeedbackModel.SilenceText)));
        Assert.That(cues.Single().Earcon, Is.EqualTo(Earcon.Error));
        Assert.That(cues.Single().Announcement, Is.EqualTo(FeedbackModel.SilenceText));

        Levels(3, -120, gateOpen: true);
        Assert.That(cues, Has.Count.EqualTo(1)); // not repeated while it is showing

        Levels(0.1, -48, gateOpen: true); // the user unmuted
        Assert.That(State.Hint, Is.Null);
    }

    [Test]
    public void AQuietRoomOrAClosedGateIsNotSilence()
    {
        Apply(new ActivationChanged(now, true, false, false, RecognitionMode.Command, true));
        Levels(3, -58, gateOpen: true);   // quiet, but a working microphone
        Levels(3, -120, gateOpen: false); // silent, but nobody is trying to talk
        Assert.That(cues, Is.Empty);
        Assert.That(State.Hint, Is.Null);
    }

    [Test]
    public void AShortSilentHoldIsWarnedWhenItEnds()
    {
        Apply(Hold(0.6, silent: true)); // a tap: too short to say anything
        Assert.That(cues, Is.Empty);

        Apply(Hold(1.2, silent: false)); // heard the room, just no speech
        Assert.That(cues, Is.Empty);

        Apply(Hold(1.2, silent: true));
        Assert.That(State.Hint!.Text, Is.EqualTo(FeedbackModel.SilenceText));
        Assert.That(cues.Single().Earcon, Is.EqualTo(Earcon.Error));

        cues.Clear();
        Apply(new CaptureStatusChanged(now, Capturing(muted: true)));
        Apply(Hold(1.2, silent: true)); // muted in Windows: the muted state explains it
        Assert.That(cues.Select(c => c.Announcement), Is.EqualTo(new[] { "Microphone muted" }));
    }
}
