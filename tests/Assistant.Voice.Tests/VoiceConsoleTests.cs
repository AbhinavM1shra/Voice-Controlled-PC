using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand;

namespace Assistant.Voice.Tests;

/// <summary>Fixed app time for the pipeline.</summary>
internal sealed class FixedClock : IClock
{
    public long NowMs { get; set; } = 1000;
}

/// <summary>Screens and typed speech for the console's tests.</summary>
internal static class Fixtures
{
    /// <summary>understand.yaml, with the mode following focus (the old way) as these tests were written for it.</summary>
    public static readonly UnderstandData Data = UnderstandData.Load() is var file
        ? file with { Config = file.Config with { Routing = file.Config.Routing with { ModeFollowsFocus = true } } } : null!;
    private static int _ids;

    public static ScreenSnapshot Screen(string process = "notepad", FocusedField? field = null) => new()
    {
        TMs = 1000,
        SnapshotId = Interlocked.Increment(ref _ids),
        FocusedApp = new FocusedApp(process, process == "notepad" ? "Notepad" : process, "Untitled"),
        FocusedField = field,
        ListState = ListState.None,
        Controls = [],
    };

    public static readonly FocusedField TextArea = new("Text editor", "Document", FieldKind.PlainText, false);

    public static SpeechResult Speech(string text, double confidence = 0.95, int id = 1) => new()
    {
        TMs = 2000,
        UtteranceId = id,
        Text = text,
        Confidence = confidence,
        Words = [],
        Activation = Activation.PushToTalk,
        EndReason = EndReason.Silence,
        Profile = Profile.Default,
        AudioMs = 900,
        LatencyMs = 300,
        Model = "test",
    };
}

/// <summary>
/// 2b: one source of truth for the listening mode. Block 2 hears about each change of Part 2's
/// mode (focus, "command mode", sleep and wake), worked out from the latest snapshot, not per
/// utterance.
/// </summary>
public class ModeSyncTests
{
    private readonly UnderstandPipeline _pipeline = new(Fixtures.Data, new FixedClock());
    private readonly List<Mode> _told = [];

    private ModeSync Sync() => new(_pipeline.State, _told.Add);

    [Fact]
    public void Focus_decides_with_no_spoken_choice()
    {
        var sync = Sync();

        Assert.True(sync.Update(Fixtures.Screen()));
        Assert.False(sync.Update(Fixtures.Screen())); // unchanged: Block 2 is not told again
        Assert.True(sync.Update(Fixtures.Screen(field: Fixtures.TextArea)));
        Assert.True(sync.Update(Fixtures.Screen()));

        Assert.Equal([Mode.Command, Mode.Dictation, Mode.Command], _told);
    }

    [Fact]
    public async Task A_spoken_mode_holds_while_focus_stays_and_clears_when_it_moves()
    {
        var sync = Sync();
        var field = Fixtures.Screen(field: Fixtures.TextArea);
        sync.Update(field);

        await _pipeline.ProcessAllAsync(Fixtures.Speech("command mode"), field);
        sync.Update(field);
        Assert.Equal(Mode.Command, sync.Current);

        sync.Update(Fixtures.Screen("winword", Fixtures.TextArea)); // focus moved: focus decides again
        Assert.Equal([Mode.Dictation, Mode.Command, Mode.Dictation], _told);
    }

    [Fact]
    public async Task Sleep_and_wake()
    {
        var sync = Sync();
        var screen = Fixtures.Screen();
        sync.Update(screen);

        await _pipeline.ProcessAllAsync(Fixtures.Speech("go to sleep"), screen);
        sync.Update(screen);
        Assert.Equal(Mode.Sleep, sync.Current);

        await _pipeline.ProcessAllAsync(Fixtures.Speech("wake up", id: 2), screen);
        sync.Update(screen);
        Assert.Equal([Mode.Command, Mode.Sleep, Mode.Command], _told);
    }
}

/// <summary>2f and the privacy rule: the utterance log carries no words unless --log-words.</summary>
public class VoiceLogTests
{
    private static async Task<JsonObject> EntryFor(string text, bool logWords)
    {
        var pipeline = new UnderstandPipeline(Fixtures.Data, new FixedClock());
        var speech = Fixtures.Speech(text, 0.93);
        var results = await pipeline.ProcessAllAsync(speech, Fixtures.Screen(field: Fixtures.TextArea));
        var times = new UtteranceTimes { SpeechStartMs = 1000, SpeechEndMs = 1700, TranscriptMs = 2000, DecodeMs = 110, Hotwords = 30, IntentMs = 2004 };
        return VoiceLog.Entry(speech, results, [], times, logWords);
    }

    [Fact]
    public async Task No_words_by_default()
    {
        const string secret = "my bank pin is four four two one";
        var entry = await EntryFor(secret, logWords: false);

        Assert.Null(entry["text"]);
        var words = WordsIn(entry);
        foreach (var word in secret.Split(' ').Where(w => w.Length > 2))
        {
            Assert.DoesNotContain(word, words);
        }
        // Lengths, confidences, routes and timings are there.
        Assert.Equal(secret.Length, entry["chars"]!.GetValue<int>());
        Assert.Equal(0.93, entry["confidence"]!.GetValue<double>());
        Assert.Equal("dictation", entry["routes"]![0]!["mode"]!.GetValue<string>());
        Assert.Equal(300, entry["timings_ms"]!["end_of_speech_to_transcript"]!.GetValue<long>());
        Assert.Equal(110, entry["timings_ms"]!["decode"]!.GetValue<long>());
    }

    [Fact]
    public async Task Dictation_args_never_reach_the_log()
    {
        // The intent's args hold the typed text; only reason and source are copied.
        var entry = await EntryFor("um the meeting moved to thursday", logWords: false);

        Assert.DoesNotContain("thursday", WordsIn(entry));
        Assert.DoesNotContain("meeting", WordsIn(entry));
    }

    [Fact]
    public async Task Block_11s_heard_hint_reaches_the_log_as_its_key_only()
    {
        // Command mode: "thanks for the update" is kind none, and Block 10 says heard.type_that {heard}.
        var pipeline = new UnderstandPipeline(Fixtures.Data, new FixedClock());
        var speech = Fixtures.Speech("thanks for the update", 0.93);
        var results = await pipeline.ProcessAllAsync(speech, Fixtures.Screen());
        var none = Assert.Single(results).intent!;
        var hint = new ActionResult
        {
            TMs = 2010, IntentId = none.IntentId, UtteranceId = none.UtteranceId, SnapshotId = none.SnapshotId,
            Action = IntentAction.None, Target = null, Status = ActionStatus.Dropped, Verified = null,
            Method = ExecMethod.None, StateBefore = null, StateAfter = null, Error = null, Sensitive = false,
            Say = Act.Execution.HeardHint.For(none), Undo = null, ExecMs = 0, VerifyMs = 0,
        };
        Assert.Equal(SayKeys.HeardTypeThat, hint.Say!.Key);
        var times = new UtteranceTimes { SpeechStartMs = 1000, SpeechEndMs = 1700, TranscriptMs = 2000, IntentMs = 2004 };

        var entry = VoiceLog.Entry(speech, results, [hint], times, logWords: false);

        Assert.Equal(SayKeys.HeardTypeThat, entry["actions"]![0]!["say"]!.GetValue<string>());
        Assert.DoesNotContain("thanks", WordsIn(entry));
        Assert.DoesNotContain("update", WordsIn(entry));
    }

    /// <summary>Every word in every string value and property name of the entry, lowercased.</summary>
    private static HashSet<string> WordsIn(JsonNode? node)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        void Add(string text)
        {
            foreach (var w in System.Text.RegularExpressions.Regex.Matches(text.ToLowerInvariant(), @"[a-z0-9]+")) words.Add(w.ToString()!);
        }
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (key, value) in o)
                    {
                        Add(key);
                        Walk(value);
                    }
                    break;
                case JsonArray a:
                    foreach (var item in a) Walk(item);
                    break;
                case JsonValue v when v.TryGetValue<string>(out var s):
                    Add(s);
                    break;
            }
        }
        Walk(node);
        return words;
    }

    [Fact]
    public async Task Log_words_adds_the_text_for_development()
    {
        var entry = await EntryFor("open notepad", logWords: true);

        Assert.Equal("open notepad", entry["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_log_file_gets_one_line_per_utterance()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voice-log-{Guid.NewGuid():N}.jsonl");
        try
        {
            using (var log = new VoiceLog(path, logWords: false))
            {
                log.Write(await EntryFor("open notepad", false));
                log.Write(await EntryFor("new line", false));
            }
            var lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.All(lines, l => Assert.NotNull(JsonNode.Parse(l)!["utterance_id"]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void No_log_file_when_the_path_is_none()
    {
        var options = VoiceOptions.Parse(["--log", "none"]);
        Assert.Null(options.LogPath);
        using var log = new VoiceLog(options.LogPath, false);
        log.Write(new JsonObject()); // nothing to write to, no throw
    }
}

/// <summary>The console's options and its yes/no reading while Block 9 waits.</summary>
public class VoiceOptionsTests
{
    [Fact]
    public void Defaults_act_with_no_words_logged()
    {
        var options = VoiceOptions.Parse([]);

        Assert.True(options.Act);
        Assert.False(options.LogWords);
        Assert.False(options.LiveCaptions);
        Assert.False(options.HandsFree);
        Assert.EndsWith("voice-log.jsonl", options.LogPath);
    }

    [Fact]
    public void Flags()
    {
        var options = VoiceOptions.Parse(["--hands-free", "--no-act", "--log-words", "--talk-key", "F9", "--wav", "a.wav", "--models", "m", "--live-captions", "--pretty"]);

        Assert.True(options.HandsFree);
        Assert.False(options.Act);
        Assert.True(options.LogWords);
        Assert.Equal("F9", options.TalkKey);
        Assert.Equal("a.wav", options.WavPath);
        Assert.Equal("m", options.ModelsDir);
        Assert.True(options.LiveCaptions);
        Assert.True(options.Pretty);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--wav")]
    public void Bad_options_throw(string arg) => Assert.Throws<ArgumentException>(() => VoiceOptions.Parse([arg]));

    [Theory]
    [InlineData("Yes.", true)]
    [InlineData("yeah", true)]
    [InlineData("Do it!", true)]
    [InlineData("No.", false)]
    [InlineData("cancel", false)]
    [InlineData("Don't.", false)]
    [InlineData("yes send it", null)]
    [InlineData("toggle bold", null)]
    [InlineData("Yeah, yeah.", true)]     // a word said twice counts once
    [InlineData("No, no.", false)]
    [InlineData("No, don't.", false)]
    [InlineData("Wait.", false)]          // only cancels
    [InlineData("Okay.", null)]           // too common in talk to be a yes
    [InlineData("Yes, do it.", true)]     // 28 Dec 2026: these answered nothing, so the question was dropped
    [InlineData("Yes, go ahead.", true)]
    [InlineData("Go ahead.", true)]
    [InlineData("Please do.", true)]
    [InlineData("Um, yes please.", true)]
    [InlineData("Yes, that's right.", true)]
    [InlineData("Never mind.", false)]
    [InlineData("No, leave it.", false)]
    [InlineData("No thank you.", false)]
    [InlineData("Don't close it.", false)]
    [InlineData("Not now.", false)]
    [InlineData("Do.", null)]
    [InlineData("Thanks.", null)]
    [InlineData("Yes, but not that one.", null)]
    [InlineData("Yes, no.", null)]
    [InlineData("No, open the other one.", null)]
    [InlineData("Go back.", null)]
    [InlineData("Sure.", null)]
    [InlineData("That's right.", null)]
    public void Yes_or_no(string heard, bool? expected) => Assert.Equal(expected, VoiceSession.YesOrNo(heard));

    [Theory]
    [InlineData("Okay.", true)]
    [InlineData("Ok, do it.", true)]
    [InlineData("Sure, go ahead.", true)]
    [InlineData("That's right.", true)]
    [InlineData("Of course.", true)]
    [InlineData("Okay, no.", false)]
    [InlineData("Okay, never mind.", false)]
    [InlineData("Okay, open Notepad.", null)] // a new command, not an answer
    [InlineData("Okay, thanks for that.", null)]
    [InlineData("Continue typing.", null)]
    public void With_the_talk_key_held_more_words_answer(string heard, bool? expected) => Assert.Equal(expected, VoiceSession.YesOrNo(heard, talkKeyHeld: true));

    [Theory]
    [InlineData("Yes, close it.", true)]
    [InlineData("Yes, close the window.", true)]
    [InlineData("Yeah, close Notepad.", true)]
    [InlineData("Okay, close it.", true)]
    [InlineData("Yes, save it.", null)]       // something else first
    [InlineData("Yes, close the tab.", null)]
    [InlineData("Yes, open Notepad.", null)]
    [InlineData("Close it.", null)]           // the command again: it asks again
    public void Yes_and_the_questions_own_words_is_a_yes(string heard, bool? expected)
    {
        var asked = VoiceSession.Pressed(IntentAction.CloseWindow, [], 1, 1, 0) with { Target = new IntentTarget(null, "Untitled", "window", "Notepad") };
        Assert.Equal(expected, VoiceSession.YesOrNo(heard, talkKeyHeld: true, asked));
    }

    [Fact]
    public void Yes_send_it_answers_the_send_buttons_question_and_no_other()
    {
        var send = VoiceSession.Pressed(IntentAction.Invoke, [], 1, 1, 0) with { Target = new IntentTarget("c3", "Send", "button", "Mail") };
        var open = VoiceSession.Pressed(IntentAction.OpenApp, new JsonObject { ["app"] = "notepad" }, 1, 1, 0);

        Assert.True(VoiceSession.YesOrNo("yes send it", asked: send));
        Assert.Null(VoiceSession.YesOrNo("yes send it", asked: open));
        Assert.True(VoiceSession.YesOrNo("yes open notepad", asked: open));
    }

    [Theory]
    [InlineData("Yes.", 0.55, true, 0.50)]
    [InlineData("Yeah.", 0.62, true, 0.75)]   // what a "no" was heard as
    [InlineData("Yeah.", 0.62, false, 0.50)]  // only about what was heard: easy to take back
    [InlineData("Yes, close it.", 0.55, true, 0.50)]
    [InlineData("Okay.", 0.55, true, 0.75)]
    public void An_unclear_yeah_does_not_close_or_send_anything(string heard, double confidence, bool cannotBeUndone, double needed) =>
        Assert.Equal(needed, VoiceSession.YesNeeds(Fixtures.Speech(heard, confidence), cannotBeUndone, new VoiceOptions()));

    [Theory]
    [InlineData("Open a new tab and", true)]
    [InlineData("Switch to", true)]
    [InlineData("Search for", true)]
    [InlineData("Click", true)]
    [InlineData("Open", true)]
    [InlineData("Open Notepad and type", true)]
    [InlineData("Open Notepad, then press", true)]
    [InlineData("Scroll down", false)]      // whole, though "scroll down three" exists too
    [InlineData("Open Notepad", false)]
    [InlineData("Click open", false)]       // the Open button
    [InlineData("Turn it on", false)]
    [InlineData("Undo that", false)]
    [InlineData("Turn the volume up", false)]
    [InlineData("", false)]
    public void Some_words_cannot_be_all_of_a_command(string heard, bool unfinished) =>
        Assert.Equal(unfinished, VoiceSession.IsUnfinishedCommand(heard, UnderstandData.Load().Commands));

    [Theory]
    [InlineData("yes", true)]
    [InlineData("no", true)]
    [InlineData("go ahead", false)]    // "go ahead and open notepad" may follow
    [InlineData("never mind", false)]
    [InlineData("not now", false)]
    public void Only_the_shortest_answers_end_at_a_short_pause(string heard, bool whole) =>
        Assert.Equal(whole, VoiceSession.IsWholeCommand(heard, UnderstandData.Load().Commands, talkKeyHeld: true));

    [Fact]
    public void A_spoken_yes_needs_confidence_050_held_and_065_hands_free_unless_set()
    {
        // 15 Dec 2026 (soft speech): was one bar of 0.8 for both.
        Assert.Equal(0.50, VoiceOptions.Parse([]).YesMinConfidence);
        Assert.Equal(0.65, VoiceOptions.Parse([]).HandsFreeYesMinConfidence);
        Assert.Equal(0.7, VoiceOptions.Parse(["--yes-confidence", "0.7"]).YesMinConfidence);
        Assert.Equal(0.75, VoiceOptions.Parse(["--hands-free-yes-confidence", "0.75"]).HandsFreeYesMinConfidence);
        Assert.Throws<ArgumentException>(() => VoiceOptions.Parse(["--yes-confidence", "2"]));
        Assert.Throws<ArgumentException>(() => VoiceOptions.Parse(["--hands-free-yes-confidence", "-1"]));
    }

    [Theory]
    [InlineData(Activation.PushToTalk, 0.55, true)]   // holding the key: it is the user
    [InlineData(Activation.PushToTalk, 0.50, true)]
    [InlineData(Activation.PushToTalk, 0.45, false)]
    [InlineData(Activation.HandsFree, 0.60, false)]   // hands-free: the room may answer too
    [InlineData(Activation.HandsFree, 0.70, true)]
    [InlineData(Activation.WakeWord, 0.60, false)]
    public void A_soft_yes_is_taken_by_how_it_was_heard(Activation activation, double confidence, bool taken)
    {
        Assert.Equal(taken, VoiceOptions.Parse([]).TakesYes(activation, confidence));
    }
}
