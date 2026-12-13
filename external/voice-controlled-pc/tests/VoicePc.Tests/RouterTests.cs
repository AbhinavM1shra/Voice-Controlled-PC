using System.Threading.Channels;
using NUnit.Framework;
using VoicePc.Activation;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Speech;

namespace VoicePc.Tests;

[TestFixture]
public class RouterTests
{
    private ActivationController activation = null!;
    private Router router = null!;

    [SetUp]
    public void SetUp()
    {
        activation = new ActivationController();
        router = NewRouter(RecognitionMode.Command);
    }

    private Router NewRouter(RecognitionMode start, RoutingOptions? options = null, bool followFocus = false, bool spelling = false)
    {
        var grammar = TestGrammar.Create(spelling: spelling);
        grammar.Slots.SetVocabulary("app", new AppNameIndex([]).Contains);
        var modes = new ModeManager(activation, start, followFocus, spelling);
        modes.Initialize(TimeSpan.Zero);
        return new Router(grammar, modes, options ?? new RoutingOptions());
    }

    private IReadOnlyList<RouteEvent> Route(TranscriptFinal final) =>
        router.Route(final, final.Time).OfType<RouteEvent>().ToList();

    private IReadOnlyList<RouteEvent> Say(string text, RecognitionMode? mode = null, double pauseBefore = 2, double pauseAfter = 0.8,
        float? confidence = 0.95f, SegmentEndReason end = SegmentEndReason.Pause, bool shift = false, long activationId = 1,
        ActivationTrigger trigger = ActivationTrigger.HandsFree, bool continues = false) =>
        Route(TestSpeech.Final(text, TestSpeech.Segment(mode ?? router.Modes.Mode, pauseBefore, pauseAfter, end, trigger, shift, continues, activationId), confidence));

    // ---- Command mode ----

    [Test]
    public void CommandModeSendsEveryUtteranceToTheCommandEngine()
    {
        var r = Say("Open Notepad.").Single();
        Assert.That(r, Is.InstanceOf<CommandRoute>());
        var command = (CommandRoute)r;
        Assert.That(command.Match!.Id, Is.EqualTo("open_app"));
        Assert.That(command.Match.Slot("app"), Is.EqualTo("notepad"));
        Assert.That(command.Reason, Is.EqualTo(RouteReason.CommandMode));

        var unmatched = (CommandRoute)Say("Pull up Chrome, please.").Single();
        Assert.That(unmatched.Match, Is.Null);
        Assert.That(unmatched.Normalized, Is.EqualTo("pull up chrome please"));
    }

    [Test]
    public void SeveralCommandsInOneBreathBecomeOneRouteEach()
    {
        // From the 6 Dec laptop run: one utterance, two commands.
        var chain = Say("Open Chrome, close edge.").Cast<CommandRoute>().ToList();
        Assert.That(chain.Select(c => c.Match!.Id), Is.EqualTo(new[] { "open_app", "close_app" }));
        Assert.That(chain[0].Match!.Slot("app"), Is.EqualTo("chrome"));
        Assert.That(chain[1].Match!.Slot("app"), Is.EqualTo("edge"));
        Assert.That(chain.Select(c => c.Text), Is.EqualTo(new[] { "Open Chrome", "close edge." }));
        Assert.That(chain.All(c => c.Reason == RouteReason.CommandChain && c.Match!.Exact), Is.True);

        // Without punctuation, exact matches still find the split; "and" / "then" join commands.
        Assert.That(Say("open chrome close edge").Cast<CommandRoute>().Select(c => c.Match!.Id), Is.EqualTo(new[] { "open_app", "close_app" }));
        Assert.That(Say("Scroll down and then show desktop.").Cast<CommandRoute>().Select(c => c.Match!.Id), Is.EqualTo(new[] { "scroll_down", "show_desktop" }));
        // A break inside one command's free text is not a chain.
        var click = (CommandRoute)Say("Click save and exit.").Single();
        Assert.That(click.Match!.Slot("element"), Is.EqualTo("save and exit"));
        // Neither is a request the grammar cannot split into commands: that is Layer 5's (the LLM's).
        var request = (CommandRoute)Say("Open Notepad and make a numbered list of eggs, milk and bread.").Single();
        Assert.That(request.Reason, Is.EqualTo(RouteReason.CommandMode));
    }

    [Test]
    public void ACommandWithAnUnrecognisedValueIsFlaggedForLayer5()
    {
        var open = (CommandRoute)Say("Open note R.").Single();
        Assert.That(open.Match!.Id, Is.EqualTo("open_app"));
        Assert.That(open.Match.Exact, Is.False); // "note r" is not an installed app
        Assert.That(((CommandRoute)Say("Open Notepad.").Single()).Match!.Exact, Is.True);
    }

    [Test]
    public void FillerOnlyUtterancesAreIgnored()
    {
        foreach (string filler in new[] { "Um", "Mm-hmm.", "Uh, um." })
        {
            var r = (IgnoredRoute)Say(filler).Single();
            Assert.That(r.Reason, Is.EqualTo(RouteReason.Filler), filler);
        }
        Assert.That(Say("Okay.").Single(), Is.InstanceOf<CommandRoute>()); // may answer a prompt, so Layer 5 decides
    }

    [Test]
    public void DictationCommandsGoToTheDictationEngineFromCommandModeToo()
    {
        var r = Say("Bold that.").Single();
        Assert.That(r, Is.InstanceOf<DictationCommandRoute>());
        Assert.That(((DictationCommandRoute)r).Match.Id, Is.EqualTo("format_bold_that"));
    }

    [Test]
    public void ControlPhrasesSwitchModesAndDriveLayer2()
    {
        Assert.That(Say("Dictation mode.").Single(), Is.InstanceOf<ControlRoute>());
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Dictation));
        Assert.That(router.Modes.Policy, Is.EqualTo(ModePolicy.Manual));
        Assert.That(activation.Mode, Is.EqualTo(RecognitionMode.Dictation)); // 800 ms endpoint from now on

        Say("Command mode.");
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Command));

        // commands.yaml: "stop listening" puts the assistant to sleep and "start listening" wakes it.
        Say("Stop listening.");
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Sleep));
        Say("Start listening.");
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Command));
    }

    [Test]
    public void ACommandModeUtteranceIsNeverMistakenForTheCommandEscape()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var r = Say("Command mode.").Single();
        Assert.That(r, Is.InstanceOf<ControlRoute>());
        Assert.That(((ControlRoute)r).Action, Is.EqualTo(ControlAction.CommandMode));
    }

    // ---- Dictation mode: the pause, exact-match and confidence rule ----

    [Test]
    public void DictationIsText()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var r = (DictationTextRoute)Say("We meet at ten.").Single();
        Assert.That(r.Text, Is.EqualTo("We meet at ten."));
        Assert.That(r.Reason, Is.EqualTo(RouteReason.Dictation));
    }

    [Test]
    public void AnIsolatedExactPhraseIsACommandWhileDictating()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var r = Say("Start numbered list.").Single();
        Assert.That(r, Is.InstanceOf<DictationCommandRoute>());
        Assert.That(r.Reason, Is.EqualTo(RouteReason.IsolatedExactPhrase));

        var app = Say("Open Notepad.").Single();
        Assert.That(app, Is.InstanceOf<CommandRoute>()); // {app} confirmed by the app index
    }

    [Test]
    public void APhraseWithoutAPauseBeforeItIsText()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var r = Say("Start numbered list.", pauseBefore: 0.1).Single();
        Assert.That(r, Is.InstanceOf<DictationTextRoute>());
        Assert.That(r.Reason, Is.EqualTo(RouteReason.NotIsolated));
    }

    [Test]
    public void APhraseRecognisedWithLowConfidenceIsText()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var r = Say("Start numbered list.", confidence: 0.3f).Single();
        Assert.That(r, Is.InstanceOf<DictationTextRoute>());
        Assert.That(r.Reason, Is.EqualTo(RouteReason.LowConfidence));

        // No confidence at all (a model without probabilities): pause and exact match decide.
        Assert.That(Say("Start numbered list.", confidence: null).Single(), Is.InstanceOf<DictationCommandRoute>());
    }

    [Test]
    public void APhraseInsideASentenceIsText()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var r = Say("Please click save on the form when you are done.").Single();
        Assert.That(r, Is.InstanceOf<DictationTextRoute>());
        Assert.That(r.Reason, Is.EqualTo(RouteReason.Dictation));
    }

    [Test]
    public void ASplitForLengthOrAHardCutIsNotAPause()
    {
        router = NewRouter(RecognitionMode.Dictation);
        Assert.That(Say("Next item.", pauseAfter: 0.2, end: SegmentEndReason.MaxLengthAtPause).Single(), Is.InstanceOf<DictationTextRoute>());
        Assert.That(Say("Next item.", end: SegmentEndReason.MaxLengthHardCut, pauseAfter: 0).Single(), Is.InstanceOf<DictationTextRoute>());
        Assert.That(Say("Next item.", continues: true).Single(), Is.InstanceOf<DictationTextRoute>());
    }

    [Test]
    public void ReleasingOrPressingTheTalkKeyCountsAsAPause()
    {
        router = NewRouter(RecognitionMode.Dictation);
        // Released 50 ms after speech: the release is the pause after it.
        Assert.That(Say("Next item.", pauseAfter: 0.05, end: SegmentEndReason.Released).Single(), Is.InstanceOf<DictationCommandRoute>());
        // First utterance of a new talk-key press, however soon after the previous one.
        Assert.That(Say("Next item.", pauseBefore: 0.1, activationId: 7, trigger: ActivationTrigger.PushToTalk).Single(),
            Is.InstanceOf<DictationCommandRoute>());
        // A second utterance in the same press needs a real pause.
        Assert.That(Say("Next item.", pauseBefore: 0.1, activationId: 7, trigger: ActivationTrigger.PushToTalk).Single(),
            Is.InstanceOf<DictationTextRoute>());
    }

    [Test]
    public void AnUtteranceIsSplitAtInternalPausesUsingWordTimings()
    {
        router = NewRouter(RecognitionMode.Dictation);
        // "review the budget | next item | book the venue" with 450 ms pauses: one segment (800 ms endpoint).
        var segment = TestSpeech.Segment(RecognitionMode.Dictation, seconds: 4.0,
            voiced: [(0.30, 1.30), (1.75, 2.35), (2.80, 3.80)]);
        var words = TestSpeech.Words(("Review", 0.30, 0.60), ("the", 0.62, 0.75), ("budget.", 0.80, 1.28),
            ("Next", 1.76, 2.00), ("item.", 2.02, 2.33), ("Book", 2.82, 3.05), ("the", 3.08, 3.20), ("venue.", 3.25, 3.78));
        var routes = Route(TestSpeech.Final("Review the budget. Next item. Book the venue.", segment, words: words));

        Assert.That(routes, Has.Count.EqualTo(3));
        Assert.That(((DictationTextRoute)routes[0]).Text, Is.EqualTo("Review the budget."));
        Assert.That(((DictationCommandRoute)routes[1]).Match.Id, Is.EqualTo("list_next"));
        Assert.That(((DictationTextRoute)routes[2]).Text, Is.EqualTo("Book the venue."));
        Assert.That(routes[0].SpeechEnd, Is.LessThan(routes[2].SpeechEnd));
    }

    [Test]
    public void PausesShorterThanTheCommandPauseDoNotSplit()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var segment = TestSpeech.Segment(RecognitionMode.Dictation, seconds: 3.0, voiced: [(0.30, 1.30), (1.50, 2.10), (2.30, 2.85)]);
        var words = TestSpeech.Words(("Review", 0.30, 0.60), ("the", 0.62, 0.75), ("budget", 0.80, 1.28),
            ("next", 1.52, 1.75), ("item", 1.78, 2.08), ("now.", 2.32, 2.80));
        var routes = Route(TestSpeech.Final("Review the budget next item now.", segment, words: words));
        Assert.That(routes.Single(), Is.InstanceOf<DictationTextRoute>());
    }

    [Test]
    public void AControlPhraseInsideAnUtteranceAppliesToTheRestOfIt()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var segment = TestSpeech.Segment(RecognitionMode.Dictation, seconds: 4.0, voiced: [(0.30, 1.00), (1.60, 2.30), (2.90, 3.80)]);
        var words = TestSpeech.Words(("Hello", 0.30, 0.95), ("command", 1.62, 1.95), ("mode.", 1.98, 2.28), ("open", 2.92, 3.20), ("notepad", 3.25, 3.78));
        var routes = Route(TestSpeech.Final("Hello command mode. open notepad", segment, words: words));
        Assert.That(routes.Select(r => r.GetType().Name), Is.EqualTo(new[] { "DictationTextRoute", "ControlRoute", "CommandRoute" }));
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Command));
    }

    // ---- Escapes ----

    [Test]
    public void ShiftWithTheTalkKeyForcesText()
    {
        var r = Say("Open Notepad.", shift: true).Single();
        Assert.That(r, Is.InstanceOf<DictationTextRoute>());
        Assert.That(r.Reason, Is.EqualTo(RouteReason.ShiftEscape));
    }

    [Test]
    public void TypeForcesTextButOnlyWhenNeededWhileDictating()
    {
        var typed = (DictationTextRoute)Say("Type hello world.").Single();
        Assert.That(typed.Text, Is.EqualTo("hello world."));
        Assert.That(typed.Reason, Is.EqualTo(RouteReason.TypeEscape));

        router = NewRouter(RecognitionMode.Dictation);
        var escaped = (DictationTextRoute)Say("Type new paragraph.").Single();
        Assert.That(escaped.Text, Is.EqualTo("new paragraph."));
        Assert.That(escaped.Reason, Is.EqualTo(RouteReason.TypeEscape));

        // An ordinary sentence that starts with "Type" keeps its first word.
        var sentence = (DictationTextRoute)Say("Type your name in the box.").Single();
        Assert.That(sentence.Text, Is.EqualTo("Type your name in the box."));
    }

    [Test]
    public void CommandForcesACommandWhenItStandsAlone()
    {
        router = NewRouter(RecognitionMode.Dictation);
        var r = Say("Command pull up Chrome.").Single();
        Assert.That(r, Is.InstanceOf<CommandRoute>());
        Assert.That(((CommandRoute)r).Normalized, Is.EqualTo("pull up chrome"));
        Assert.That(r.Reason, Is.EqualTo(RouteReason.CommandEscape));

        Assert.That(Say("Command bold that.").Single(), Is.InstanceOf<DictationCommandRoute>());
        // Not alone: a sentence that happens to start with "Command".
        Assert.That(Say("Command and control matter.", pauseBefore: 0.1).Single(), Is.InstanceOf<DictationTextRoute>());
    }

    // ---- Sleep and spelling ----

    [Test]
    public void SleepIgnoresEverythingButTheWakePhrase()
    {
        Say("Go to sleep.");
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Sleep));
        Assert.That(activation.Mode, Is.EqualTo(RecognitionMode.Sleep));
        Assert.That(Say("Open Notepad.").Single(), Is.InstanceOf<IgnoredRoute>());
        Assert.That(Say("Wake up.").Single(), Is.InstanceOf<ControlRoute>());
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Command));
    }

    [Test]
    public void SpellingModeIsShelvedByDefault()
    {
        // Shelved on 7 Dec 2026: no phrase, request or start-up mode enters Spelling, and its phrases
        // are neither recognised nor biased towards, until RoutingOptions.Spelling is turned back on.
        var command = Say("Spelling mode.").Single();
        Assert.That(command, Is.InstanceOf<CommandRoute>());
        Assert.That(((CommandRoute)command).Match, Is.Null);
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Command));

        router = NewRouter(RecognitionMode.Dictation);
        Assert.That(Say("Spell that.").Single(), Is.InstanceOf<DictationTextRoute>());
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Dictation));

        var modes = new ModeManager(activation, RecognitionMode.Spelling);
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Command));
        Assert.That(modes.Apply(ControlAction.SpellingMode, TimeSpan.Zero), Is.Empty);
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Command));

        var grammar = TestGrammar.Create();
        Assert.That(grammar.Entries.Any(e => e.Action == ControlAction.SpellingMode || e.Id.StartsWith("spelling.", StringComparison.Ordinal)), Is.False);
        Assert.That(GrammarHotwords.ForMode(grammar, RecognitionMode.Command), Does.Not.Contain("spelling mode"));
        Assert.That(GrammarHotwords.ForDictation(grammar), Does.Not.Contain("spell that"));
    }

    // The shelved spelling code, kept working for when it is picked up again (spelling: true).

    [Test]
    public void SpellingCollectsCharactersUntilDone()
    {
        router = NewRouter(RecognitionMode.Dictation, spelling: true);
        Say("Spell that.");
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Spelling));
        Assert.That(((SpellingRoute)Say("Cap alpha bravo.").Single()).Characters, Is.EqualTo("Ab"));
        Assert.That(((SpellingRoute)Say("one two").Single()).Characters, Is.EqualTo("12"));
        Assert.That(Say("Herman.").Single(), Is.InstanceOf<IgnoredRoute>());
        var backspace = (SpellingRoute)Say("Backspace two.").Single();
        Assert.That(backspace.Action, Is.EqualTo(SpellingAction.Backspace));
        Assert.That(backspace.Characters, Is.EqualTo("2"));
        Assert.That(((SpellingRoute)Say("Done.").Single()).Action, Is.EqualTo(SpellingAction.Done));
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Dictation)); // back where it came from
    }

    [Test]
    public void LettersAndDoneInOneBreathSpellAndFinish()
    {
        router = NewRouter(RecognitionMode.Spelling, spelling: true);
        var routes = Say("x ray yankee zulu done");
        Assert.That(((SpellingRoute)routes[0]).Characters, Is.EqualTo("xyz"));
        Assert.That(((SpellingRoute)routes[1]).Action, Is.EqualTo(SpellingAction.Done));
        Assert.That(router.Modes.Mode, Is.EqualTo(RecognitionMode.Command));
    }

    [Test]
    public void NothingRecognisedIsIgnoredAndCancelledSegmentsAreDropped()
    {
        Assert.That(Say("...").Single().Reason, Is.EqualTo(RouteReason.Empty));
        Assert.That(Say("Open Notepad.", end: SegmentEndReason.Cancelled), Is.Empty);
    }

    // ---- Mode manager ----

    [Test]
    public void TheModeFollowsFocusUntilTheUserPicksOne()
    {
        var modes = new ModeManager(activation, RecognitionMode.Command, followFocus: true);
        modes.Initialize(TimeSpan.Zero);
        modes.OnFocus(new FocusInfo(true, false, "notepad", "Document", null), TimeSpan.FromSeconds(1));
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Dictation));
        Assert.That(activation.Mode, Is.EqualTo(RecognitionMode.Dictation));
        modes.OnFocus(new FocusInfo(false, false, "explorer", "ListItem", null), TimeSpan.FromSeconds(2));
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Command));

        modes.Apply(ControlAction.DictationMode, TimeSpan.FromSeconds(3));
        modes.OnFocus(new FocusInfo(false, false, "explorer", "ListItem", null), TimeSpan.FromSeconds(4));
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Dictation)); // picked by voice: focus no longer switches
        Assert.That(modes.Policy, Is.EqualTo(ModePolicy.Manual));

        modes.Apply(ControlAction.AutoMode, TimeSpan.FromSeconds(5));
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Command)); // follows the last focus again
    }

    [Test]
    public void SleepAndSpellingReturnToTheModeFocusCallsFor()
    {
        var modes = new ModeManager(activation, RecognitionMode.Command, followFocus: true);
        modes.Apply(ControlAction.Sleep, TimeSpan.Zero);
        modes.OnFocus(new FocusInfo(true, false, "winword", "Document", null), TimeSpan.FromSeconds(1));
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Sleep)); // still asleep
        var events = modes.Apply(ControlAction.Wake, TimeSpan.FromSeconds(2));
        Assert.That(modes.Mode, Is.EqualTo(RecognitionMode.Dictation));
        Assert.That(events.OfType<RoutingModeChanged>().Single().Mode, Is.EqualTo(RecognitionMode.Dictation));
    }

    // ---- Host ----

    [Test]
    public async Task TheHostPassesEventsThroughAndAddsRoutesInOrder()
    {
        var input = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RoutingHost(input.Reader, activation, TestGrammar.Create(), new RoutingOptions { FollowFocus = true }, useEventTime: true);
        host.Router.Grammar.Slots.SetVocabulary("app", new AppNameIndex([]).Contains);
        host.Start();

        var segment = TestSpeech.Segment(RecognitionMode.Command);
        input.Writer.TryWrite(new UtteranceEnded(segment.EmittedAt, segment));
        input.Writer.TryWrite(TestSpeech.Final("Open Notepad.", segment));
        host.ReportFocus(new FocusInfo(true, false, "notepad", "Document", null));
        input.Writer.TryWrite(new InputLevel(TimeSpan.FromSeconds(500), -30, -70, false, false));
        input.Writer.Complete();

        var events = new List<SpeechEvent>();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            events.Add(e);
        }
        await host.Completion;

        var kinds = events.Select(e => e.GetType().Name).ToList();
        Assert.That(kinds[0], Is.EqualTo("RoutingModeChanged"));
        int ended = kinds.IndexOf("UtteranceEnded");
        int final = kinds.IndexOf("TranscriptFinal");
        int route = kinds.IndexOf("CommandRoute");
        Assert.That(ended, Is.LessThan(final));
        Assert.That(final, Is.LessThan(route));
        Assert.That(kinds, Does.Contain("FocusChanged"));
        Assert.That(kinds, Does.Contain("InputLevel"));
        Assert.That(events.OfType<RoutingModeChanged>().Last().Mode, Is.EqualTo(RecognitionMode.Dictation));
        Assert.That(host.Mode, Is.EqualTo(RecognitionMode.Dictation));
    }

    [Test]
    public async Task StopCancelsTheUtteranceInProgress()
    {
        var input = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RoutingHost(input.Reader, activation, TestGrammar.Create());
        host.Start();
        host.RequestStop();
        host.Request(ControlAction.DictationMode);
        input.Writer.Complete();
        var events = new List<SpeechEvent>();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            events.Add(e);
        }
        Assert.That(events.OfType<ControlRoute>().Single().Action, Is.EqualTo(ControlAction.Stop));
        Assert.That(events.OfType<RoutingModeChanged>().Last().Mode, Is.EqualTo(RecognitionMode.Dictation));
    }
}
