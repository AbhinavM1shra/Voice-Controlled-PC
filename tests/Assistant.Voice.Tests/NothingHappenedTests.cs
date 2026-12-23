using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist;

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
    [InlineData("no_match")]
    [InlineData(SlmEscalation.ReasonNotACommand)]
    [InlineData(SlmEscalation.ReasonAsks)]
    public void Other_reasons_keep_the_bar_as_it_was(string reason) => Assert.Null(VoiceSession.WhyNothing(None(reason)));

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
