using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;

namespace Assistant.Voice.Tests;

/// <summary>
/// 17 Dec 2026, "sometimes nothing happens": when block 6b gave nothing to run, the bar now says why
/// (the model was too slow, the steps could not be worked out, the thing is not on screen), the
/// utterance log says which check failed in one word, and an exception leaves a log line.
/// </summary>
public class NothingHappenedTests
{
    private static Intent None(string reason, string? kind = null)
    {
        var args = new JsonObject { ["reason"] = reason, ["heard"] = "open notepad and write hello", ["source"] = "slm" };
        if (kind is not null) args[SlmEscalation.RejectedKindArg] = kind;
        return new Intent
        {
            TMs = 1000, IntentId = 7, UtteranceId = 3, SnapshotId = 900, Source = IntentSource.Speech, Kind = IntentKind.None,
            Action = IntentAction.None, Target = null, Args = args, Confidence = 0.9, TStartMs = 500, TEndMs = 900,
        };
    }

    private static SpeechResult Heard(string text) => new()
    {
        TMs = 1000, UtteranceId = 3, Text = text, Confidence = 0.9, Words = [], Activation = Activation.PushToTalk,
        EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "parakeet",
    };

    private static ModeDecision Decision(string words) => new()
    {
        TMs = 1000, UtteranceId = 3, SnapshotId = 900, Mode = Mode.Command, NormalizedText = words,
        Checks = new ModeChecks(true, ValidInState: true, true, true), DictationStyle = DictationStyle.Clean,
    };

    [Theory]
    [InlineData(SlmEscalation.ReasonUnavailable, SlmEscalation.RejectedKind.Timeout, "did not answer in time")]
    [InlineData(SlmEscalation.ReasonUnavailable, null, "did not answer in time")]
    [InlineData(SlmEscalation.ReasonUnavailable, SlmEscalation.RejectedKind.Error, "Something went wrong")]
    [InlineData(SlmEscalation.ReasonInvalid, SlmEscalation.RejectedKind.BadCall, "Couldn't work out the steps")]
    [InlineData(SlmEscalation.ReasonInvalid, SlmEscalation.RejectedKind.NotOnScreen, "Couldn't find that on the screen")]
    public void The_bar_says_why_the_model_gave_nothing_to_run(string reason, string? kind, string says)
    {
        var why = VoiceSession.WhyNothing(None(reason, kind));
        Assert.NotNull(why);
        Assert.Contains(says, why);
        Assert.Contains("nothing was done", why);
    }

    [Theory]
    [InlineData("no_match")] // Block 11's hint covers it: not a command I know, "type that" to type it
    [InlineData(SlmEscalation.ReasonNotACommand)]
    [InlineData(SlmEscalation.ReasonAsks)]
    public void Other_reasons_keep_the_bar_as_it_was(string reason) => Assert.Null(VoiceSession.WhyNothing(None(reason)));

    // ---- 28 Dec 2026: whatever ends with nothing done says why -------------------------------------------------

    [Theory]
    [InlineData("no_match")]
    [InlineData("not_said_alone")]
    [InlineData("not_confident")]
    [InlineData("no_control_match")]
    public void Words_heard_too_unsurely_for_the_model_say_so(string reason)
    {
        var speech = Heard("open notepad and write hello") with { Confidence = 0.2 };
        var screen = Fixtures.Screen();
        var escalation = new UnderstandPipeline(Fixtures.Data, new FixedClock()).Escalation;
        var notAsked = escalation.WhyNotEscalate(Decision("open notepad and write hello"), None(reason), speech, screen, new PipelineState());

        Assert.Equal("Heard “open notepad and write hello”, but not clearly enough to act on it. Say it again.", VoiceSession.WhyNothing(None(reason), notAsked));
    }

    [Fact]
    public void A_name_that_is_not_on_the_screen_says_which()
    {
        var intent = None("no_control_match");
        intent.Args["control_query"] = "pricing";
        Assert.Equal("Couldn't find “pricing” on the screen, so nothing was done.", VoiceSession.WhyNothing(intent, SlmEscalation.NotAskedNoModel));
    }

    [Fact]
    public void With_no_model_running_a_longer_command_says_so() =>
        Assert.Contains("the language model isn't running, so only exact commands work", VoiceSession.WhyNothing(None("no_match"), SlmEscalation.NotAskedNoModel));

    [Theory]
    [InlineData(SlmEscalation.ReasonNotConfident, "wasn't sure enough what to do")]
    [InlineData(SlmEscalation.ReasonOtherApp, "another app")]
    public void A_pick_that_was_not_used_is_no_longer_silent(string reason, string says) => Assert.Contains(says, VoiceSession.WhyNothing(None(reason)));

    [Theory]
    [InlineData(true, "that only works inside a list")]
    [InlineData(false, "that only works outside a list")]
    public void A_list_command_in_the_wrong_place_says_where_it_works(bool needsList, string says)
    {
        var intent = None("not_valid_in_state");
        intent.Args[CommandEngine.NeedsListArg] = needsList;
        Assert.Contains(says, VoiceSession.WhyNothing(intent));
    }

    [Theory]
    [InlineData(null, "There is no number 9 on the screen.")]
    [InlineData(false, "No numbers are showing, and nothing here is called 9. Say “show numbers” first.")]
    public void A_number_that_is_not_there_says_so(bool? shown, string says)
    {
        var intent = None(CommandEngine.ReasonNoSuchNumber);
        intent.Args["number"] = 9;
        if (shown is { } s) intent.Args[CommandEngine.NumbersShownArg] = s;
        Assert.Equal(says, VoiceSession.WhyNothing(intent));
    }

    [Theory]
    [InlineData(NotHeard.NoWords, Activation.PushToTalk, null, "couldn't make out any words")]
    [InlineData(NotHeard.Ignored, Activation.HandsFree, "background voice: only 8 dB above the room noise", "too quiet to be sure it was yours")]
    [InlineData(NotHeard.Ignored, Activation.HandsFree, "unclear speech: confidence 0.31", "not clearly")]
    [InlineData(NotHeard.Discarded, Activation.PushToTalk, null, "another key was pressed")]
    [InlineData(NotHeard.NoSpeech, Activation.PushToTalk, null, "Heard no speech while you held Right Shift")]
    public void Speech_that_never_became_words_is_on_the_bar(string why, Activation activation, string? ignored, string says) =>
        Assert.Contains(says, NotHeard.Line(why, activation, "Right Shift", ignored));

    [Theory]
    [InlineData(NotHeard.NoWords, Activation.HandsFree)] // a door, a cough: nobody spoke to the app
    [InlineData(NotHeard.WhileSpeaking, Activation.HandsFree)]
    public void A_noise_in_the_room_is_not(string why, Activation activation) => Assert.Null(NotHeard.Line(why, activation, "Right Shift"));

    [Fact]
    public void Both_leave_a_line_in_the_log()
    {
        var entry = VoiceLog.NotHeardEntry(NotHeard.Ignored, 12, Activation.HandsFree, 900, "unclear speech: confidence 0.31");
        Assert.Equal("not_heard", entry["kind"]!.GetValue<string>());
        Assert.Equal("ignored", entry["why"]!.GetValue<string>());
        Assert.Equal(12, entry["utterance_id"]!.GetValue<int>());
        Assert.Equal("hands_free", entry["activation"]!.GetValue<string>());
        Assert.Equal("unclear speech: confidence 0.31", entry["detail"]!.GetValue<string>());
        Assert.Null(VoiceLog.NotHeardEntry(NotHeard.NoSpeech, null, Activation.PushToTalk, 1500)["utterance_id"]);
        var quiet = VoiceLog.NotHeardEntry(NotHeard.NoWords, 13, Activation.HandsFree, 900, times: new UtteranceTimes { SpeechDbfs = -48.5f, NoiseDbfs = -57f });
        Assert.Equal((-48.5f, -57f), (quiet["speech_dbfs"]!.GetValue<float>(), quiet["noise_dbfs"]!.GetValue<float>()));

        var takeover = VoiceLog.TakeoverEntry(7, "mouse moved", "thinking", planPaused: true);
        Assert.Equal("takeover", takeover["kind"]!.GetValue<string>());
        Assert.Equal("mouse_moved", takeover["what"]!.GetValue<string>());
        Assert.Equal("thinking", takeover["during"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false, "chrome.exe", null, true)]
    [InlineData(false, "chrome.exe", true, false)]            // the page shows the words
    [InlineData(true, "chrome.exe", null, false)]             // a box had the cursor
    [InlineData(true, "chrome.exe", false, true)]             // but it does not show them: an editor on a web page often does not
    [InlineData(false, "WindowsTerminal.exe", null, false)]   // takes words, and names no box
    public void Words_that_may_not_be_there_say_so(bool box, string process, bool? verified, bool says)
    {
        var typed = None("typed") with { Kind = IntentKind.Dictation, Action = IntentAction.TypeText };
        var result = new ActionResult
        {
            TMs = 1500, IntentId = 7, UtteranceId = 3, SnapshotId = 900, Action = IntentAction.TypeText, Target = null, Status = ActionStatus.Done, Verified = verified,
            Method = ExecMethod.Keyboard, StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
        };
        var screen = Fixtures.Screen() with { FocusedApp = new FocusedApp(process, "App", "Window"), FocusedField = box ? new FocusedField("Search", "Edit", FieldKind.PlainText, false) : null };

        Assert.Equal(says, VoiceSession.TypedNowhere(typed, result, screen) is not null);
        Assert.Null(VoiceSession.TypedNowhere(typed, result with { Status = ActionStatus.Failed }, screen));
        Assert.Null(VoiceSession.TypedNowhere(typed with { Action = IntentAction.NewLine }, result, screen));
    }

    // ---- the talk key held through a pause (28 Dec 2026) ---------------------------------------------------------

    [Theory]
    [InlineData("stop", true)]
    [InlineData("Cancel.", true)]
    [InlineData("Yes.", true)]
    [InlineData("no", true)]
    [InlineData("pause", true)]
    [InlineData("continue", true)]
    [InlineData("scroll down", false)] // "... a bit more" may follow
    [InlineData("open", false)]
    [InlineData("stop the music", false)]
    [InlineData("", false)]
    public void Only_words_that_never_begin_a_longer_command_end_at_the_short_pause(string said, bool whole) =>
        Assert.Equal(whole, VoiceSession.IsWholeCommand(said, Fixtures.Data.Commands, talkKeyHeld: true));

    [Theory]
    [InlineData("stop", true)]
    [InlineData("yes", true)]
    [InlineData("scroll down", true)]
    [InlineData("Undo.", true)]
    [InlineData("click", false)]        // "... pricing" may follow
    [InlineData("open notepad", false)] // "... and write a letter" may follow
    [InlineData("open a new tab and", false)]
    [InlineData("", false)]
    public void Hands_free_a_command_phrase_that_names_nothing_does_too(string said, bool whole) =>
        Assert.Equal(whole, VoiceSession.IsWholeCommand(said, Fixtures.Data.Commands, talkKeyHeld: false));

    [Fact]
    public void A_file_can_be_replayed_as_if_the_key_were_held()
    {
        var held = VoiceOptions.Parse(["--wav-held", "said.wav"]);
        Assert.Equal("said.wav", held.WavPath);
        Assert.True(held.WavHoldsKey);
        Assert.False(VoiceOptions.Parse(["--wav", "said.wav"]).WavHoldsKey);
    }

    [Fact]
    public void The_running_app_can_hear_files_instead_of_the_microphone()
    {
        Assert.True(VoiceOptions.Parse(["--hear-files"]) is { HearFiles: true, WavPath: null, Bar: true });
        Assert.False(VoiceOptions.Parse([]).HearFiles);
    }

    [Fact]
    public void A_command_is_never_explained_as_nothing()
    {
        var command = None(SlmEscalation.ReasonInvalid) with { Kind = IntentKind.Command, Action = IntentAction.OpenApp };
        Assert.Null(VoiceSession.WhyNothing(command));
    }

    [Fact]
    public void The_utterance_log_says_which_check_failed_without_any_words()
    {
        var intent = None(SlmEscalation.ReasonInvalid, SlmEscalation.RejectedKind.NotSaid);
        intent.Args["slm_rejected"] = "type_text \"secret words\" never said";
        var entry = VoiceLog.Entry(Heard("open notepad and write hello"), [(Decision("open notepad and write hello"), intent)], [], new UtteranceTimes(), logWords: false);

        var route = entry["routes"]![0]!;
        Assert.Equal(SlmEscalation.RejectedKind.NotSaid, route["slm_rejected_kind"]!.GetValue<string>());
        var line = entry.ToJsonString();
        Assert.DoesNotContain("secret", line);
        Assert.DoesNotContain("hello", line);
    }

    [Fact]
    public void The_utterance_log_counts_misheard_commands_without_their_words()
    {
        var command = None("no_match") with { Kind = IntentKind.Command, Action = IntentAction.CloseWindow };
        command.Args[CommandEngine.AskFirstArg] = true;
        command.Args[UnderstandPipeline.SoundsLikeArg] = 0.96;
        var entry = VoiceLog.Entry(Heard("loss everything"), [(Decision("loss everything"), command)], [], new UtteranceTimes(), logWords: false);

        var route = entry["routes"]![0]!;
        Assert.True(route["ask_first"]!.GetValue<bool>());
        Assert.Equal(0.96, route["sounds_like"]!.GetValue<double>());
        Assert.Null(route["as_said"]);
        Assert.DoesNotContain("loss", entry.ToJsonString());
    }

    [Fact]
    public void An_exception_is_logged_with_its_type_and_place_but_not_its_message()
    {
        Exception thrown;
        try
        {
            throw new InvalidOperationException("the words open notepad");
        }
        catch (Exception e)
        {
            thrown = e;
        }
        var entry = VoiceLog.ErrorEntry(5, thrown);

        Assert.Equal("error", entry["kind"]!.GetValue<string>());
        Assert.Equal(5, entry["utterance_id"]!.GetValue<int>());
        Assert.Equal(nameof(InvalidOperationException), entry["error"]!.GetValue<string>());
        Assert.NotNull(entry["at"]);
        Assert.DoesNotContain("notepad", entry.ToJsonString());
    }
}
