using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Config;
using Assistant.Voice.Tests.Support;

namespace Assistant.Voice.Tests;

/// <summary>
/// Feedback experiment 1, step 1 (15 Dec 2026): --feedback, and its own log of what was dictated.
/// Without the flag nothing is made; with it, dictation in dictation mode only, never a password.
/// </summary>
public class FeedbackLogTests
{
    private static SpeechResult Heard(params (string W, double Conf)[] words) => Fixtures.Speech(string.Join(' ', words.Select(w => w.W)), words.Min(w => w.Conf)) with
    {
        Words = words.Select((w, i) => new WordInfo(w.W, i * 300, i * 300 + 250, w.Conf)).ToList(),
        EndReason = EndReason.KeyReleased,
    };

    private static ActionResult Result(Intent intent, ActionStatus status = ActionStatus.Done, bool sensitive = false) => new()
    {
        TMs = 3000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action,
        Target = null, Status = status, Verified = null, Method = ExecMethod.Keyboard, StateBefore = null, StateAfter = null, Error = null,
        Sensitive = sensitive, Say = null, Undo = null, ExecMs = 5, VerifyMs = 0,
    };

    /// <summary>Part 2's own decision and intent for the words, on a screen with a text field.</summary>
    private static async Task<(ModeDecision Decision, Intent Intent, ScreenSnapshot Screen)> Dictate(SpeechResult speech, FocusedField? field = null)
    {
        var screen = Fixtures.Screen(field: field ?? Fixtures.TextArea);
        var pipeline = new UnderstandPipeline(Fixtures.Data, new FixedClock());
        var results = await pipeline.ProcessAllAsync(speech, screen);
        var (decision, intent) = Assert.Single(results);
        Assert.NotNull(intent);
        return (decision, intent, screen);
    }

    [Fact]
    public void The_flag_is_off_unless_given()
    {
        Assert.False(VoiceOptions.Parse([]).Feedback);
        Assert.True(VoiceOptions.Parse(["--feedback"]).Feedback);
        Assert.Null(FeedbackLog.For(VoiceOptions.Parse([]), new FeedbackConfig(), new FixedClock()));
        Assert.NotNull(FeedbackLog.For(VoiceOptions.Parse(["--feedback"]), new FeedbackConfig(), new FixedClock()));
    }

    [Fact]
    public void The_log_goes_to_demo_output_feedback_by_session()
    {
        var path = FeedbackLog.DefaultPath("20261215-101500-ab12");

        Assert.EndsWith(Path.Combine("demo", "output", "feedback", "20261215-101500-ab12.jsonl"), path);
        Assert.Contains(path, new FeedbackLog(path, "s", new FeedbackConfig(), new FixedClock()).Notice);
    }

    [Fact]
    public async Task A_dictation_in_dictation_mode_is_logged_with_its_words()
    {
        var speech = Heard(("um", 0.5), ("hello", 0.9), ("there", 0.4));
        var (decision, intent, screen) = await Dictate(speech);

        var logged = FeedbackLog.Utterance("s1", speech, Mode.Dictation, decision, intent, screen, Result(intent));

        Assert.NotNull(logged);
        ContractSchema.AssertValid(logged);
        Assert.Equal(["um", "hello", "there"], logged.Heard.Select(w => w.W));
        Assert.Equal([false, false, true], logged.Heard.Select(w => w.IsLastWord));
        Assert.Equal(0.4, logged.Heard[2].Conf);
        Assert.Equal(intent.Args["text"]!.GetValue<string>(), logged.TypedText);
        var filler = Assert.Single(logged.Dropped);
        Assert.Equal(("um", RemovalKind.Filler), (filler.Text, filler.Kind));
        Assert.Equal([0], filler.Heard);
        Assert.Equal(("notepad", "Notepad"), (logged.App.Process, logged.App.Name));
        Assert.Equal(EndReason.KeyReleased, logged.EndReason);
        Assert.Equal(ActionStatus.Done, logged.Status);
        Assert.Null(logged.Typed); // step 2 makes the map
    }

    [Fact]
    public async Task A_dictation_held_as_unsure_is_not_typed_so_not_logged()
    {
        // thresholds.unsure_dictation_below (0.35): 3+ words heard below it are held, not typed. The
        // utterance's confidence is its weakest word's, so no typed word of 3+ is ever below 0.35.
        var speech = Heard(("hello", 0.9), ("there", 0.8), ("friend", 0.2));
        var (decision, intent, screen) = await Dictate(speech);
        Assert.Equal(IntentKind.None, intent.Kind);

        Assert.Null(FeedbackLog.Utterance("s1", speech, Mode.Dictation, decision, intent, screen, Result(intent)));
    }

    [Fact]
    public async Task Command_mode_logs_nothing()
    {
        var speech = Heard(("hello", 0.9), ("there", 0.8));
        var (decision, intent, screen) = await Dictate(speech);

        Assert.Null(FeedbackLog.Utterance("s1", speech, Mode.Command, decision, intent, screen, Result(intent)));
        Assert.Null(FeedbackLog.Utterance("s1", speech, null, decision, intent, screen, Result(intent)));
    }

    [Fact]
    public async Task A_command_said_while_dictating_logs_nothing()
    {
        var speech = Heard(("new", 0.95), ("line", 0.95));
        var (decision, intent, screen) = await Dictate(speech);
        Assert.NotEqual(IntentAction.TypeText, intent.Action);

        Assert.Null(FeedbackLog.Utterance("s1", speech, Mode.Dictation, decision, intent, screen, Result(intent)));
    }

    [Fact]
    public async Task A_password_field_is_never_logged()
    {
        var speech = Heard(("open", 0.9), ("sesame", 0.9), ("today", 0.9));
        var password = new FocusedField("Password", "Edit", FieldKind.PlainText, true);
        var (decision, intent, screen) = await Dictate(speech, password);

        Assert.Null(FeedbackLog.Utterance("s1", speech, Mode.Dictation, decision, intent, screen, Result(intent)));
        var (d2, i2, s2) = await Dictate(speech);
        Assert.Null(FeedbackLog.Utterance("s1", speech, Mode.Dictation, d2, i2, s2, Result(i2, sensitive: true)));
    }

    [Fact]
    public async Task The_file_holds_start_utterances_and_one_end_each_valid()
    {
        var path = Path.Combine(Path.GetTempPath(), $"feedback-test-{Guid.NewGuid():N}.jsonl");
        try
        {
            var speech = Heard(("hello", 0.9), ("there", 0.45));
            var (decision, intent, screen) = await Dictate(speech);
            using (var log = new FeedbackLog(path, "s1", new FeedbackConfig(), new FixedClock()))
            {
                log.Start();
                log.Write(FeedbackLog.Utterance(log.Session, speech, Mode.Dictation, decision, intent, screen, Result(intent))!);
                log.End();
                log.End(); // once only
            }

            var lines = File.ReadAllLines(path);
            Assert.Equal(3, lines.Length);
            var messages = lines.Select(ContractJson.Deserialize).ToList();
            foreach (var message in messages) ContractSchema.AssertValid(message);
            Assert.Equal([MessageType.FeedbackSession, MessageType.FeedbackUtterance, MessageType.FeedbackSession], messages.Select(m => m.Type));
            var start = (FeedbackSession)messages[0];
            Assert.Equal((FeedbackEvent.Start, 0.30, 0.60, 5, "Ctrl+Alt+W"), (start.Event, start.RedBelow, start.YellowBelow, start.RecentUtterances, start.MarkHotkey));
            Assert.Equal(FeedbackEvent.End, ((FeedbackSession)messages[2]).Event);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
