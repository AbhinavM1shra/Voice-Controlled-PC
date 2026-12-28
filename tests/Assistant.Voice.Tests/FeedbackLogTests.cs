using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Voice.Tests.Support;

namespace Assistant.Voice.Tests;

/// <summary>
/// Feedback experiment 1, steps 1-2 (15 Dec 2026): --feedback, and its own log of what was
/// dictated. Without the flag nothing is made; with it, dictation in dictation mode only, never a
/// password; each typed token with its heard words and doubt level.
/// </summary>
public class FeedbackLogTests
{
    private static readonly FeedbackConfig Config = new();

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
    [Theory]
    [InlineData("Rahul.", "Fazahul", true, "Rahul")]
    [InlineData("Canteen.", "candy.", false, "canteen.")]
    [InlineData("Yes, so here the model.", "candy", false, "Yes, so here the model.")] // more than a correction: typed as it is
    public async Task A_dictation_over_the_word_picked_on_the_panel_is_typed_to_fit(string said, string old, bool startsSentence, string typed)
    {
        var (_, intent, _) = await Dictate(Heard([.. said.Split(' ').Select(w => (w, 0.9))]));
        var before = intent.Args.ToJsonString();

        var over = FeedbackLog.Over(intent, new SelectedWord(old, startsSentence), Fixtures.Data.Config);

        Assert.Equal((typed, true), (over.Args["text"]!.GetValue<string>(), over.Args["over_selection"]!.GetValue<bool>()));
        Assert.Equal(before, intent.Args.ToJsonString()); // the intent Block 7 made is not changed
    }

    private static async Task<(ModeDecision Decision, Intent Intent, ScreenSnapshot Screen)> Dictate(SpeechResult speech, FocusedField? field = null,
        UnderstandData? data = null)
    {
        var screen = Fixtures.Screen(field: field ?? Fixtures.TextArea);
        var pipeline = new UnderstandPipeline(data ?? Fixtures.Data, new FixedClock());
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
        Assert.Null(FeedbackLog.For(VoiceOptions.Parse([]), Config, new FixedClock()));
        Assert.NotNull(FeedbackLog.For(VoiceOptions.Parse(["--feedback"]), Config, new FixedClock()));
    }

    /// <summary>A dictation typed word for word as heard.</summary>
    private static FeedbackUtterance Typed(int id, string text) => new()
    {
        TMs = 1000, Session = "s1", UtteranceId = id, IntentId = id, App = new FeedbackApp("notepad", "Notepad"), EndReason = EndReason.KeyReleased,
        Confidence = 0.9, Heard = text.Split(' ').Select(w => new FeedbackHeardWord(w, 0.9, false)).ToList(), TypedText = text,
        Typed = text.Split(' ').Select((w, k) => new FeedbackTypedWord(w, [k], 0.9, Doubt.None, false)).ToList(), Dropped = [],
        BoostedText = null, UnboostedText = null, UnboostedMs = null, Status = ActionStatus.Done,
    };

    [Theory]
    [InlineData(10, true)]
    [InlineData(9, false)]
    public void The_report_adds_script_totals_when_the_session_is_a_run_of_the_script(int dictated, bool totals)
    {
        // Round 2, step 1: the same totals as tools/feedback-report/score_script.py, from 10 script lines found.
        var dir = Path.Combine(Path.GetTempPath(), $"feedback-script-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var script = Path.Combine(dir, "script.tsv");
            var lines = Enumerable.Range(1, 12).Select(k => $"Line number {k} is about item {k} today.").ToList();
            File.WriteAllLines(script, ["id\tsay\texpected", .. lines.Select((l, k) => $"A{k + 1}\t{l}\t{l}")]);
            using var log = new FeedbackLog(Path.Combine(dir, "s1.jsonl"), "s1", Config, new FixedClock(), script);
            for (var k = 0; k < dictated; k++) log.Write(Typed(k + 1, k == 0 ? "Line number 1 is about atom 1 today." : lines[k]));

            var report = log.ReportLines().ToList();
            Assert.Equal(log.Report().Lines(), report.Take(log.Report().Lines().Count()));
            if (totals)
            {
                Assert.Equal("  script lines: 10 found, 80 expected words, 1 error(s): 1 hearing, 0 formatting, 0 unknown; misheard words colored: 0 of 1 " +
                    "(tools/feedback-report/score_script.py lists them)", report[^1]);
            }
            else
            {
                Assert.Equal(log.Report().Lines().Count(), report.Count);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Without_a_script_file_the_report_is_as_before()
    {
        var path = Path.Combine(Path.GetTempPath(), $"feedback-test-{Guid.NewGuid():N}.jsonl");
        try
        {
            using var log = new FeedbackLog(path, "s1", Config, new FixedClock(), Path.Combine(Path.GetTempPath(), "no-such-script.tsv"));
            log.Write(Typed(1, "Hello there."));
            Assert.Equal(log.Report().Lines(), log.ReportLines());
            Assert.EndsWith(Path.Combine("demo", "feedback-script-v2.tsv"), FeedbackLog.DefaultScriptPath());
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Round 3, step 3: --extra-hotwords is off by default, needs --feedback, and is in the session record.</summary>
    [Fact]
    public void The_session_says_whether_the_extra_hotwords_were_on()
    {
        Assert.False(VoiceOptions.Parse(["--feedback"]).ExtraHotwords);
        Assert.True(VoiceOptions.Parse(["--extra-hotwords", "--feedback"]).ExtraHotwords);
        Assert.Throws<ArgumentException>(() => VoiceOptions.Parse(["--extra-hotwords"]));
        Assert.True(FeedbackLog.For(VoiceOptions.Parse(["--feedback", "--extra-hotwords"]), Config, new FixedClock())!.ExtraHotwords);

        foreach (var extra in new[] { false, true })
        {
            var path = Path.Combine(Path.GetTempPath(), $"feedback-test-{Guid.NewGuid():N}.jsonl");
            try
            {
                using (var log = new FeedbackLog(path, "s1", Config, new FixedClock(), extraHotwords: extra))
                {
                    log.Start();
                    log.End();
                }
                var sessions = File.ReadAllLines(path).Select(ContractJson.Deserialize).Cast<FeedbackSession>().ToList();
                Assert.Equal([extra, extra], sessions.Select(s => s.ExtraHotwords));
                foreach (var s in sessions) ContractSchema.AssertValid(s);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>They are hotwords in dictation mode only, and only when asked for; nothing else changes.</summary>
    [Fact]
    public void Extra_hotwords_go_to_Block_4_while_dictating()
    {
        var data = UnderstandData.Load();
        var dictation = Block4Phrases.For(data, Mode.Dictation).ToList();

        Assert.Equal(CommandPhrases.Hotwords(data.Commands, Mode.Dictation).Concat(data.Formatting.Hotwords), dictation);
        Assert.DoesNotContain("Rahul", dictation);
        Assert.Equal([.. data.Config.ExtraHotwords, .. dictation], Block4Phrases.For(data, Mode.Dictation, extra: true));
        Assert.Equal([.. CommandPhrases.Hotwords(data.Commands, Mode.Command), .. Block4Phrases.Folders], Block4Phrases.For(data, Mode.Command, extra: true));
        Assert.DoesNotContain("downloads folder", dictation);
    }

    [Fact]
    public void The_log_goes_to_demo_output_feedback_by_session()
    {
        var path = FeedbackLog.DefaultPath("20261215-101500-ab12");

        Assert.EndsWith(Path.Combine("demo", "output", "feedback", "20261215-101500-ab12.jsonl"), path);
        Assert.Contains(path, new FeedbackLog(path, "s", Config, new FixedClock()).Notice);
    }

    [Fact]
    public async Task A_dictation_in_dictation_mode_is_logged_with_its_words()
    {
        var speech = Heard(("um", 0.5), ("hello", 0.9), ("there", 0.4));
        var (decision, intent, screen) = await Dictate(speech);

        var logged = FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent));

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
        Assert.Null(logged.UnboostedText);
        Assert.Null(logged.UnboostedMs);

        // Step 2: "Hello there." -- the filler is not shown, "there" is yellow and the last word.
        Assert.NotNull(logged.Typed);
        Assert.Equal(["Hello", "there."], logged.Typed.Select(t => t.Text));
        Assert.Equal([[1], [2]], logged.Typed.Select(t => t.Heard.ToArray()));
        Assert.Equal([Doubt.None, Doubt.Yellow], logged.Typed.Select(t => t.Doubt));
        Assert.Equal([false, true], logged.Typed.Select(t => t.IsLastWord));
    }

    [Fact]
    public async Task A_word_the_decode_without_hotwords_heard_differently_is_at_least_yellow()
    {
        var speech = Heard(("we", 0.95), ("read", 0.95), ("the", 0.95), ("word", 0.92), ("slowly", 0.9));
        var (decision, intent, screen) = await Dictate(speech);
        var plain = new UnboostedText(speech.UtteranceId, speech.Text, "we read the world slowly", ["we", "read", "the", "world", "slowly"], 140);

        var logged = FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent), plain);

        Assert.NotNull(logged);
        ContractSchema.AssertValid(logged);
        Assert.Equal([Doubt.None, Doubt.None, Doubt.None, Doubt.Yellow, Doubt.None], logged.Typed!.Select(t => t.Doubt));
        Assert.Equal(("we read the world slowly", 140), (logged.UnboostedText, logged.UnboostedMs));
        Assert.Equal(speech.Text, logged.BoostedText);
    }

    /// <summary>Round 3, step 2: how much audio was decoded, the limits, what was kept around the speech, and what a cut moved.</summary>
    [Fact]
    public async Task The_audio_of_a_dictation_is_logged()
    {
        var speech = Heard(("we", 0.95), ("read", 0.95), ("it", 0.95));
        var (decision, intent, screen) = await Dictate(speech);
        var audio = new SegmentAudio(speech.UtteranceId, 12700, 20000, 15000, 300, 112, 3700, 2500);

        var logged = FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent), audio: audio)!;
        var without = FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent))!;

        ContractSchema.AssertValid(logged);
        ContractSchema.AssertValid(without);
        var json = System.Text.Json.Nodes.JsonNode.Parse(ContractJson.Serialize(logged))!;
        Assert.Equal([12700, 20000, 15000, 300, 112, 3700, 2500], new[] { "audio_ms", "audio_limit_ms", "audio_pause_limit_ms", "audio_before_ms", "audio_after_ms", "audio_carried_in_ms", "audio_carried_out_ms" }
            .Select(f => json[f]!.GetValue<int>()));
        Assert.Equal(audio, FeedbackReplay.Audio(logged)); // --replay-text keeps them
        Assert.Null(without.AudioMs);
        Assert.Null(FeedbackReplay.Audio(without));
    }

    [Fact]
    public async Task A_dictation_held_as_unsure_is_not_typed_so_not_logged()
    {
        // thresholds.unsure_dictation_below (0.35): 3+ words heard below it are held, not typed. The
        // utterance's confidence is its weakest word's, so no typed word of 3+ is ever below 0.35.
        var speech = Heard(("hello", 0.9), ("there", 0.8), ("friend", 0.2));
        var (decision, intent, screen) = await Dictate(speech);
        Assert.Equal(IntentKind.None, intent.Kind);

        Assert.Null(FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent)));
    }

    [Fact]
    public async Task With_feedback_held_and_noise_dictation_is_typed_and_shows_red()
    {
        var data = FeedbackLog.TypingUnsure(Fixtures.Data);
        var held = Heard(("hello", 0.9), ("there", 0.8), ("friend", 0.2));
        var noise = Heard(("cat", 0.1), ("hat", 0.12));

        var (d1, i1, s1) = await Dictate(held, data: data);
        var (d2, i2, s2) = await Dictate(noise, data: data);

        Assert.Equal((IntentKind.Dictation, IntentAction.TypeText), (i1.Kind, i1.Action));
        var logged = FeedbackLog.Utterance("s1", Config, held, Mode.Dictation, d1, i1, s1, Result(i1));
        Assert.Equal([Doubt.None, Doubt.None, Doubt.Red], logged!.Typed!.Select(t => t.Doubt));
        Assert.Equal(IntentAction.TypeText, i2.Action);
        var loggedNoise = FeedbackLog.Utterance("s1", Config, noise, Mode.Dictation, d2, i2, s2, Result(i2))!;
        Assert.Contains(Doubt.Red, loggedNoise.Typed!.Select(t => t.Doubt));
        // Round 2, step 2: each logged as would_drop, with the rule.
        Assert.Equal((true, WouldDropReason.Unsure), (logged.WouldDrop, logged.WouldDropReason));
        Assert.Equal((true, WouldDropReason.Noise), (loggedNoise.WouldDrop, loggedNoise.WouldDropReason));
        ContractSchema.AssertValid(logged);
        ContractSchema.AssertValid(loggedNoise);
    }

    [Fact]
    public async Task With_feedback_a_clear_dictation_is_not_would_drop()
    {
        var speech = Heard(("hello", 0.9), ("there", 0.8), ("friend", 0.85));
        var (decision, intent, screen) = await Dictate(speech, data: FeedbackLog.TypingUnsure(Fixtures.Data));

        var logged = FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent))!;
        Assert.Equal((false, (WouldDropReason?)null), (logged.WouldDrop, logged.WouldDropReason));
        var json = ContractJson.ToNode(logged);
        Assert.False(json["would_drop"]!.GetValue<bool>());
        Assert.Null(json["would_drop_reason"]);
    }

    [Fact]
    public async Task Without_feedback_held_and_noise_dictation_is_not_typed_as_before()
    {
        var (_, held, _) = await Dictate(Heard(("hello", 0.9), ("there", 0.8), ("friend", 0.2)));
        var (_, noise, _) = await Dictate(Heard(("cat", 0.1), ("hat", 0.12)));

        Assert.Equal((IntentKind.None, IntentKind.None), (held.Kind, noise.Kind));
        Assert.Null(held.Args["would_drop"]);
        Assert.Null(noise.Args["would_drop"]);
    }

    [Fact]
    public void Typing_unsure_changes_only_the_two_dictation_rules()
    {
        var before = Fixtures.Data.Config.Thresholds;
        var after = FeedbackLog.TypingUnsure(Fixtures.Data).Config.Thresholds;

        Assert.Equal(before with { TypeWouldDrop = true }, after);
        Assert.False(before.TypeWouldDrop); // the data itself is unchanged
    }

    [Fact]
    public async Task Command_mode_logs_nothing()
    {
        var speech = Heard(("hello", 0.9), ("there", 0.8));
        var (decision, intent, screen) = await Dictate(speech);

        Assert.Null(FeedbackLog.Utterance("s1", Config, speech, Mode.Command, decision, intent, screen, Result(intent)));
        Assert.Null(FeedbackLog.Utterance("s1", Config, speech, null, decision, intent, screen, Result(intent)));
    }

    [Fact]
    public async Task A_command_said_while_dictating_logs_nothing()
    {
        var speech = Heard(("new", 0.95), ("line", 0.95));
        var (decision, intent, screen) = await Dictate(speech);
        Assert.NotEqual(IntentAction.TypeText, intent.Action);

        Assert.Null(FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent)));
    }

    [Fact]
    public async Task A_password_field_is_never_logged()
    {
        var speech = Heard(("open", 0.9), ("sesame", 0.9), ("today", 0.9));
        var password = new FocusedField("Password", "Edit", FieldKind.PlainText, true);
        var (decision, intent, screen) = await Dictate(speech, password);

        Assert.Null(FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, decision, intent, screen, Result(intent)));
        var (d2, i2, s2) = await Dictate(speech);
        Assert.Null(FeedbackLog.Utterance("s1", Config, speech, Mode.Dictation, d2, i2, s2, Result(i2, sensitive: true)));
    }

    [Fact]
    public async Task The_file_holds_start_utterances_and_one_end_each_valid()
    {
        var path = Path.Combine(Path.GetTempPath(), $"feedback-test-{Guid.NewGuid():N}.jsonl");
        try
        {
            var speech = Heard(("hello", 0.9), ("there", 0.45));
            var (decision, intent, screen) = await Dictate(speech);
            using (var log = new FeedbackLog(path, "s1", Config, new FixedClock()))
            {
                log.Start();
                log.Write(FeedbackLog.Utterance(log.Session, log.Config, speech, Mode.Dictation, decision, intent, screen, Result(intent))!);
                log.Write(FeedbackLog.Action(log.Session, new WordChange(speech.UtteranceId, intent.IntentId, 1, FeedbackActionKind.Deleted, "there.", null, Doubt.Yellow, 0.45, 900, FeedbackHow.Panel), 2000));
                // Step 6: the report is made from what was written.
                var report = log.Report();
                Assert.Equal((1, 2, 1, 1), (report.Dictations, report.Words, report.Corrected, report.CaughtYellow));
                log.End();
                log.End(); // once only
            }

            var lines = File.ReadAllLines(path);
            Assert.Equal(4, lines.Length);
            var messages = lines.Select(ContractJson.Deserialize).ToList();
            foreach (var message in messages) ContractSchema.AssertValid(message);
            Assert.Equal([MessageType.FeedbackSession, MessageType.FeedbackUtterance, MessageType.FeedbackAction, MessageType.FeedbackSession], messages.Select(m => m.Type));
            var start = (FeedbackSession)messages[0];
            Assert.Equal((FeedbackEvent.Start, 0.30, 0.60, 5, "Ctrl+Alt+W"), (start.Event, start.RedBelow, start.YellowBelow, start.RecentUtterances, start.MarkHotkey));
            Assert.Equal(FeedbackEvent.End, ((FeedbackSession)messages[3]).Event);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

/// <summary>
/// Feedback experiment 1, step 2: the typed-token map on Block 7's real output (its formatter
/// writes numbers, amounts, dates and names), for sentences like the test script's.
/// </summary>
public class FeedbackMapOnBlock7Tests
{
    private static async Task<FeedbackUtterance> Typed(string sentence, string unsureWord)
    {
        var words = sentence.Split(' ').Select((w, i) => new WordInfo(w, i * 300, i * 300 + 250, w == unsureWord ? 0.4 : 0.95)).ToList();
        var speech = Fixtures.Speech(sentence, words.Min(w => w.Conf!.Value)) with { Words = words };
        var screen = Fixtures.Screen(field: Fixtures.TextArea);
        var pipeline = new UnderstandPipeline(Fixtures.Data, new FixedClock());
        var (decision, intent) = Assert.Single(await pipeline.ProcessAllAsync(speech, screen));
        Assert.NotNull(intent);
        var result = new ActionResult
        {
            TMs = 3000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action,
            Target = null, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard, StateBefore = null, StateAfter = null,
            Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 5, VerifyMs = 0,
        };
        var logged = FeedbackLog.Utterance("s1", new FeedbackConfig(), speech, Mode.Dictation, decision, intent, screen, result);
        Assert.NotNull(logged);
        Assert.NotNull(logged.Typed);
        ContractSchema.AssertValid(logged);
        return logged;
    }

    [Theory]
    [InlineData("i have twenty three apples", "three", "23")]
    [InlineData("rahul owes priya five lakh rupees", "lakh", "5")]
    [InlineData("call me on nine eight seven six five four three two one zero", "two", "9")]
    [InlineData("the meeting is on friday at three thirty", "thirty", "3")]
    [InlineData("the budget is two crore", "crore", "2")]
    public async Task Every_typed_word_comes_from_heard_words_and_takes_the_lowest(string sentence, string unsureWord, string typedPart)
    {
        var logged = await Typed(sentence, unsureWord);
        var dropped = logged.Dropped.SelectMany(d => d.Heard).ToHashSet();

        foreach (var token in logged.Typed!.Where(t => t.Text.Any(char.IsLetterOrDigit)))
        {
            Assert.NotEmpty(token.Heard);
            Assert.Equal(token.Heard.Min(i => logged.Heard[i].Conf), token.Conf);
        }
        // Every heard word Block 7 kept is behind some typed word.
        var behind = logged.Typed!.SelectMany(t => t.Heard).ToHashSet();
        Assert.All(Enumerable.Range(0, logged.Heard.Count).Where(i => !dropped.Contains(i)), i => Assert.Contains(i, behind));
        // The unsure word's token is yellow, and holds the written form.
        var unsure = logged.Heard.Select((w, i) => (w, i)).Single(x => x.w.W == unsureWord).i;
        var unsureToken = Assert.Single(logged.Typed!, t => t.Heard.Contains(unsure));
        Assert.Equal(Doubt.Yellow, unsureToken.Doubt);
        Assert.Contains(typedPart, logged.TypedText);
    }
}

/// <summary>Feedback experiment 1, step 4: each thing the tester does to a word, as feedback.action.</summary>
public class FeedbackActionLogTests
{
    [Theory]
    [InlineData(FeedbackActionKind.Deleted, FeedbackHow.Panel, null)]
    [InlineData(FeedbackActionKind.Replaced, FeedbackHow.Edit, "Rahul")]
    [InlineData(FeedbackActionKind.Selected, FeedbackHow.Panel, null)]
    [InlineData(FeedbackActionKind.TextMoved, FeedbackHow.Panel, null)]
    [InlineData(FeedbackActionKind.MarkedWrong, FeedbackHow.Panel, null)]
    [InlineData(FeedbackActionKind.Moved, FeedbackHow.Edit, "Rahl")]
    [InlineData(FeedbackActionKind.Cleared, FeedbackHow.Edit, null)]
    [InlineData(FeedbackActionKind.ReplacedByDictation, FeedbackHow.Panel, "Rahul.", 13)]
    [InlineData(FeedbackActionKind.Overwritten, FeedbackHow.Panel, "And then we went on from there.", 13)]
    public void Each_action_is_a_valid_feedback_action(FeedbackActionKind kind, FeedbackHow how, string? after, int? by = null)
    {
        var change = new WordChange(12, 13, 1, kind, "Rahl", after, Doubt.Yellow, 0.42, 4300, how) { ByUtteranceId = by };

        var logged = FeedbackLog.Action("20261215-101500-ab12", change, 9000);

        ContractSchema.AssertValid(logged);
        Assert.Equal((12, 13, 1, kind, "Rahl", after, how, 4300L), (logged.UtteranceId, logged.IntentId, logged.WordIndex, logged.Action, logged.Before, logged.After, logged.How, logged.MsSinceTyped));
        Assert.Equal(by, logged.ByUtteranceId);
    }

    [Fact]
    public void The_console_line_says_what_happened()
    {
        Assert.Equal("  (feedback: #12 \"Rahl\" changed to \"Rahul\", 4.3 s after typing)",
            FeedbackLog.Line(new WordChange(12, 12, 1, FeedbackActionKind.Replaced, "Rahl", "Rahul", Doubt.Yellow, 0.42, 4300)));
        Assert.Equal("  (feedback: #12 \"Rahl\" deleted (panel), 2.0 s after typing)",
            FeedbackLog.Line(new WordChange(12, 12, 1, FeedbackActionKind.Deleted, "Rahl", null, Doubt.Yellow, 0.42, 2000, FeedbackHow.Panel)));
        Assert.Equal("  (feedback: #12 \"Rahl\" cleared, 2.0 s after typing: not a correction)",
            FeedbackLog.Line(new WordChange(12, 12, 1, FeedbackActionKind.Cleared, "Rahl", null, Doubt.Yellow, 0.42, 2000)));
        Assert.Equal("  (feedback: #12 \"Rahl\" replaced by saying \"Rahul.\" (#13))",
            FeedbackLog.Line(new WordChange(12, 12, 1, FeedbackActionKind.ReplacedByDictation, "Rahl", "Rahul.", Doubt.Yellow, 0.42, 2000, FeedbackHow.Panel) { ByUtteranceId = 13 }));
        Assert.Equal("  (feedback: #12 \"Rahl\" was still selected and #13 was typed over it: not a correction)",
            FeedbackLog.Line(new WordChange(12, 12, 1, FeedbackActionKind.Overwritten, "Rahl", "And then we went on.", Doubt.Yellow, 0.42, 2000, FeedbackHow.Panel) { ByUtteranceId = 13 }));
        Assert.Equal("  (feedback: #12 \"Rahl\" marked wrong (panel))",
            FeedbackLog.Line(new WordChange(12, 12, 1, FeedbackActionKind.MarkedWrong, "Rahl", null, Doubt.Yellow, 0.42, 2000, FeedbackHow.Panel)));
        Assert.Equal("  (feedback: #12 \"Rahl\" marked wrong (hotkey))",
            FeedbackLog.Line(new WordChange(12, 12, 1, FeedbackActionKind.MarkedWrong, "Rahl", null, Doubt.Yellow, 0.42, 2000, FeedbackHow.Hotkey)));
        Assert.Contains("press Ctrl+Alt+W to mark them wrong", FeedbackLog.HotkeyNotice(Hotkey.Parse("Ctrl+Alt+W"), registered: true));
        Assert.Contains("Ctrl+Alt+W is taken by another program", FeedbackLog.HotkeyNotice(Hotkey.Parse("Ctrl+Alt+W"), registered: false));
    }
}
