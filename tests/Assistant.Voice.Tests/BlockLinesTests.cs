using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Voice.Tests;

/// <summary>
/// The voice console's one line per block: Block 5's mode and checks, Block 6's grammar match,
/// whether Block 6b asked the model (and why not), Block 7's text, and Block 9/10's result.
/// </summary>
public class BlockLinesTests
{
    private static ModeDecision Decision(Mode mode, bool known = true) => new()
    {
        TMs = 0, UtteranceId = 1, SnapshotId = 1, Mode = mode, NormalizedText = "x",
        Checks = new ModeChecks(known, true, true, true), DictationStyle = DictationStyle.Clean,
    };

    private static Intent Intent(IntentKind kind, IntentAction action, JsonObject args, IntentTarget? target = null) => new()
    {
        TMs = 0, IntentId = 7, UtteranceId = 1, SnapshotId = 1, Source = IntentSource.Speech, Kind = kind, Action = action,
        Target = target, Args = args, Confidence = 0.93, TStartMs = 0, TEndMs = 0,
    };

    [Fact]
    public void Block_5_shows_the_mode_and_its_four_checks()
    {
        Assert.Equal("  Block 5   command (known phrase yes, valid here yes, said alone yes, confident yes)",
            BlockLines.Block5(Decision(Mode.Command)));
        Assert.EndsWith("known phrase no, valid here yes, said alone yes, confident yes), style clean",
            BlockLines.Block5(Decision(Mode.Dictation, known: false)));
    }

    [Fact]
    public void A_grammar_match_names_the_action_and_says_6b_was_not_needed()
    {
        var intent = Intent(IntentKind.Command, IntentAction.OpenApp, new JsonObject { ["app"] = "calculator", ["matched_phrase"] = "open <app>" });

        var lines = BlockLines.Part2(Decision(Mode.Command), intent, "the grammar matched");

        Assert.Equal("  Block 6   open_app app=calculator, confidence 0.93", lines[1]);
        Assert.Equal("  Block 6b  not asked: the grammar matched", lines[2]);
    }

    [Fact]
    public void No_grammar_match_says_why_6b_was_not_asked()
    {
        var intent = Intent(IntentKind.None, IntentAction.None, new JsonObject { ["reason"] = "no_match", ["heard"] = "please send" });

        var lines = BlockLines.Part2(Decision(Mode.Command), intent, "the model is not running");

        Assert.Equal("  Block 6   no command (no_match)", lines[1]);
        Assert.Equal("  Block 6b  not asked: the model is not running", lines[2]);
    }

    [Fact]
    public void A_pick_by_the_model_is_shown_as_6b()
    {
        var intent = Intent(IntentKind.Command, IntentAction.Invoke,
            new JsonObject { ["source"] = "slm", ["slm_latency_ms"] = 52, ["model"] = "phi" },
            new IntentTarget("c12", "Send", "button", "Outlook"));

        var lines = BlockLines.Part2(Decision(Mode.Command), intent, null);

        Assert.Equal("  Block 6   no grammar match", lines[1]);
        Assert.Equal("  Block 6b  the model picked invoke \"Send\" in 52 ms, confidence 0.93", lines[2]);
    }

    [Fact]
    public void A_model_answer_that_was_not_used_says_why()
    {
        var intent = Intent(IntentKind.None, IntentAction.None, new JsonObject
        {
            ["source"] = "slm", ["reason"] = "slm_other_app", ["grammar_reason"] = "no_match", ["slm_latency_ms"] = 61,
            ["slm_rejected"] = "the words name Teams, not Outlook",
        });

        var lines = BlockLines.Part2(Decision(Mode.Command), intent, null);

        Assert.Equal("  Block 6   no command (no_match)", lines[1]);
        Assert.Equal("  Block 6b  asked, no command: slm_other_app after 61 ms (the words name Teams, not Outlook)", lines[2]);
    }

    [Fact]
    public void Dictation_shows_Block_7s_text()
    {
        var intent = Intent(IntentKind.Dictation, IntentAction.TypeText, new JsonObject { ["text"] = "See you at 5." });

        var lines = BlockLines.Part2(Decision(Mode.Dictation), intent, "dictation, not a command");

        Assert.Equal(2, lines.Count);
        Assert.Equal("  Block 7   type \"See you at 5.\"", lines[1]);
    }

    [Theory]
    [InlineData(ActionStatus.Done, true, null, "  Block 9/10 done: open_app (checked: it changed, by shell)")]
    [InlineData(ActionStatus.Failed, null, ActionErrors.FocusChanged, "  Block 9/10 failed: open_app (error focus_changed, by shell)")]
    [InlineData(ActionStatus.NeedsConfirm, null, null, "  Block 9    needs_confirm: open_app")]
    public void Block_9_and_10_show_the_status_and_why(ActionStatus status, bool? verified, string? error, string line)
    {
        var result = new ActionResult
        {
            TMs = 0, IntentId = 7, UtteranceId = 1, SnapshotId = 1, Action = IntentAction.OpenApp, Target = null, Status = status,
            Verified = verified, Method = ExecMethod.Shell, StateBefore = null, StateAfter = null, Error = error, Sensitive = false,
            Say = null, Undo = null, ExecMs = 0, VerifyMs = 0,
        };

        Assert.Equal(line, BlockLines.Block9And10(result));
    }
}
