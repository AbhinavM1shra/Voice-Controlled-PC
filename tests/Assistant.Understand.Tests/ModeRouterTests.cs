using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Block 5. Examples A-E are covered in ExampleTests; these are the edges.</summary>
public class ModeRouterTests
{
    [Fact]
    public void Next_item_mid_sentence_without_a_list_is_dictation()
    {
        var (decision, intent) = new Run().Say("let's move on to the next item on the agenda | 0.95");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(new ModeChecks(KnownPhrase: true, ValidInState: false, SaidAlone: false, Confident: true), decision.Checks);
        Assert.Equal(IntentAction.TypeText, intent!.Action);
    }

    [Fact]
    public void Next_item_mid_sentence_inside_a_list_is_still_dictation()
    {
        var (decision, _) = new Run(FakeApp.Word, ListState.Numbered).Say("let's move on to the next item on the agenda | 0.95");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(new ModeChecks(KnownPhrase: true, ValidInState: true, SaidAlone: false, Confident: true), decision.Checks);
    }

    [Fact]
    public void Next_item_alone_without_a_list_is_dictation()
    {
        var (decision, intent) = new Run(FakeApp.Word).Say("next item | 0.95");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.False(decision.Checks.ValidInState);
        Assert.Equal("Next item.", IntentArgs.Read<DictationArgs>(intent!.Args).Text);
    }

    [Fact]
    public void Next_item_alone_inside_a_list_is_a_command()
    {
        var (decision, intent) = new Run(FakeApp.Word, ListState.Numbered).Say("next item | 0.95");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.ListNext, intent!.Action);
    }

    [Theory]
    [InlineData(ListState.None)]
    [InlineData(ListState.Numbered)]
    public void Literal_next_item_is_always_typed(ListState list)
    {
        var (decision, intent) = new Run(FakeApp.Word, list).Say("literal next item | 0.97");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal("literal next item", decision.NormalizedText);
        var args = IntentArgs.Read<DictationArgs>(intent!.Args);
        Assert.Equal("Next item.", args.Text);
        var removed = Assert.Single(args.Removed);
        Assert.Equal(RemovalKind.EscapeWord, removed.Kind);
        Assert.Equal([0, 0], removed.WordIndex);
    }

    [Fact]
    public void Low_confidence_command_phrase_is_dictation()
    {
        // Under thresholds.exact_command_confident (0.30) since 15 Dec 2026; was 0.50 under 0.60.
        var (decision, _) = new Run().Say("click send | 0.25");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(new ModeChecks(true, true, true, Confident: false), decision.Checks);
    }

    [Fact]
    public void A_command_heard_between_060_and_085_is_a_command_that_Block_9_asks_about()
    {
        // thresholds.confident 0.60 (2026-12-08, the field test): Part 2 sends it; Block 9 asks below 0.85.
        var (decision, intent) = new Run().Say("click send | 0.70");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.True(decision.Checks.Confident);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal(0.70, intent.Confidence);
    }

    [Fact]
    public void Confidence_exactly_at_threshold_is_confident()
    {
        // An exact phrase: thresholds.exact_command_confident (15 Dec 2026).
        Assert.True(new Run().Say("click send | 0.30").Decision.Checks.Confident);
        Assert.False(new Run().Say("click send | 0.29").Decision.Checks.Confident);
        // Other wordings (tolerant matching): thresholds.confident.
        Assert.True(new Run(FakeApp.Word).Say("begin a bulleted list | 0.60").Decision.Checks.Confident);
        Assert.False(new Run(FakeApp.Word).Say("begin a bulleted list | 0.59").Decision.Checks.Confident);
    }

    [Fact]
    public void Stammer_fragments_are_rescored_from_the_words_that_remain()
    {
        var (decision, intent) = new Run(FakeApp.Word).Say("c:0.62 c:0.6 close:0.86 this:0.9 | 0.81 | hands_free | stammer");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal("close this", decision.NormalizedText);
        Assert.True(decision.Checks.Confident);
        Assert.Equal(0.81, intent!.Confidence); // the intent still carries Part 1's confidence
    }

    [Fact]
    public void A_command_after_a_filler_is_judged_on_its_own_words()
    {
        // 15 Dec 2026 live run: "Mm-hmm." at 0.27 made "command mode" (0.90, 0.97) unsure, and it was typed.
        var (decision, intent) = new Run(FakeApp.Word).Say("Mm-hmm.:0.27 command:0.90 mode.:0.97 | 0.27");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.True(decision.Checks.Confident);
        Assert.Equal(IntentAction.SetMode, intent!.Action);
    }

    [Fact]
    public void Only_fillers_before_a_command_are_left_out_of_its_confidence()
    {
        Assert.False(new Run(FakeApp.Word).Say("okay:0.27 command:0.90 mode.:0.97 | 0.27").Decision.Checks.Confident);
        // 17 Dec 2026 merge: an exact phrase needs only thresholds.exact_command_confident (0.30, soft speech), so the
        // command's own weak word is below that here.
        Assert.False(new Run(FakeApp.Word).Say("um:0.90 command:0.25 mode.:0.97 | 0.25").Decision.Checks.Confident);
    }

    [Fact]
    public void Stammer_without_word_confidences_falls_back_to_speech_confidence()
    {
        var (decision, _) = new Run(FakeApp.Word).Say("c c close this | 0.25 | hands_free | stammer"); // under 0.30 (exact phrase)

        Assert.False(decision.Checks.Confident);
        Assert.Equal(Mode.Dictation, decision.Mode);
    }

    [Fact]
    public void Low_confidence_words_that_remain_still_fail()
    {
        var (decision, _) = new Run(FakeApp.Word).Say("c:0.9 c:0.9 close:0.2 this:0.3 | 0.95 | stammer"); // the words left average 0.25, under 0.30

        Assert.False(decision.Checks.Confident);
    }

    [Fact]
    public void Leftover_words_mean_not_said_alone()
    {
        var (decision, _) = new Run().Say("click send when you are ready | 0.95");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.True(decision.Checks.KnownPhrase);
        Assert.False(decision.Checks.SaidAlone);
    }

    [Fact]
    public void Ordinary_dictation_has_no_known_phrase()
    {
        var (decision, _) = new Run().Say("thanks for the update | 0.95");

        Assert.Equal(new ModeChecks(KnownPhrase: false, ValidInState: true, SaidAlone: false, Confident: true), decision.Checks);
        Assert.Equal(Mode.Dictation, decision.Mode);
    }

    [Fact]
    public void Nothing_left_after_normalising_is_ignored()
    {
        var run = new Run();
        Assert.Equal(Mode.Ignore, run.Say("... | 0.9").Decision.Mode);
        var (decision, intent) = run.Say("literal | 0.9");
        Assert.Equal(Mode.Ignore, decision.Mode);
        Assert.Null(intent);
    }

    [Fact]
    public void Clean_apps_and_verbatim_apps()
    {
        var run = new Run();
        Assert.Equal(DictationStyle.Clean, run.Say("hello there | 0.9").Decision.DictationStyle);

        var terminal = run.Screen.Current with
        {
            FocusedApp = new FocusedApp("WindowsTerminal.exe", "Windows Terminal", "PowerShell"),
            FocusedField = new FocusedField("Terminal input", "Edit", FieldKind.Terminal, false),
        };
        var speech = new FakeSpeechSource(new ScriptedClock(20_000)).Parse("git status | 0.9");
        Assert.Equal(DictationStyle.Verbatim, run.Process(speech, terminal).Decision.DictationStyle);

        var codeField = run.Screen.Current with
        {
            FocusedApp = new FocusedApp("notepad.exe", "Notepad", "x.cs"),
            FocusedField = new FocusedField("Text editor", "Document", FieldKind.Code, false),
        };
        Assert.Equal(DictationStyle.Verbatim, run.Process(speech, codeField).Decision.DictationStyle);
    }

    [Fact]
    public void Verbatim_mode_overrides_the_app_default()
    {
        var run = new Run();
        var (_, intent) = run.Say("verbatim mode | 0.95");
        Assert.Equal(IntentAction.SetMode, intent!.Action);
        Assert.Equal("verbatim", intent.Args["dictation_style"]!.GetValue<string>());

        Assert.Equal(DictationStyle.Verbatim, run.Say("hello there | 0.9").Decision.DictationStyle);
        run.Say("clean mode | 0.95");
        Assert.Equal(DictationStyle.Clean, run.Say("hello there | 0.9").Decision.DictationStyle);
    }

    [Fact]
    public void Sleep_mode_ignores_everything_but_wake_up()
    {
        var run = new Run();
        Assert.Equal(IntentAction.PauseListening, run.Say("go to sleep | 0.95").Intent!.Action);
        Assert.Equal(RouterMode.Sleep, run.Pipeline.State.Mode);

        var (asleep, nothing) = run.Say("click send | 0.95");
        Assert.Equal(Mode.Sleep, asleep.Mode);
        Assert.Null(nothing);

        var (wake, intent) = run.Say("wake up | 0.95");
        Assert.Equal(Mode.Command, wake.Mode);
        Assert.Equal(IntentAction.SetMode, intent!.Action);
        Assert.Equal(RouterMode.Normal, run.Pipeline.State.Mode);

        Assert.Equal(Mode.Command, run.Say("click send | 0.95").Decision.Mode);
    }

    [Fact]
    public void Wake_up_is_not_a_command_while_awake()
    {
        Assert.Equal(Mode.Dictation, new Run().Say("wake up | 0.95").Decision.Mode);
    }

    [Fact]
    public void Spelling_mode_is_unreachable()
    {
        // Spelling was shelved on 7 Dec; since 9 Dec (issue 7) commands.yaml has no phrase that enters it.
        var run = new Run();
        foreach (var phrase in new[] { "start spelling", "spelling mode", "spell that" })
        {
            var (decision, intent) = run.Say($"{phrase} | 0.95");
            Assert.NotEqual(IntentAction.SetMode, intent?.Action);
            Assert.Equal(RouterMode.Normal, run.Pipeline.State.Mode);
            Assert.NotEqual(Mode.Spelling, decision.Mode);
        }
        Assert.Equal(Mode.Dictation, run.Say("k r i s | 0.9").Decision.Mode);
    }
}
