using System.Text.Json.Nodes;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Understand;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace Assistant.Voice.Tests;

/// <summary>What the page Permissions promises (24 Dec 2026): each of its lines is what Block 9 does, with the words in data/.</summary>
public class SafetyLinesTests
{
    private static readonly SafetyGate Gate = new(new SafetyOptions { RiskWords = UnderstandData.Load().Config.RiskWords }); // as EngineParts makes it

    [Theory]
    [InlineData("Send")]
    [InlineData("Delete")]
    [InlineData("Pay now")]
    [InlineData("Sign out")]
    [InlineData("Uninstall")]
    [InlineData("Install")]
    [InlineData("Allow")]
    [InlineData("Accept all")]
    [InlineData("I agree")]
    [InlineData("Share")]
    [InlineData("Move to Trash")]
    [InlineData("Wire money")]
    public void Buttons_like_these_always_ask_and_a_thumbs_up_is_not_enough(string name)
    {
        foreach (var exact in (bool[])[false, true])
        {
            var verdict = Gate.Judge(Command(IntentAction.Invoke, 1, exact, new IntentTarget("c1", name, "Button", "App")));
            Assert.Equal((GateDecision.Ask, GateReasons.RiskyControl), (verdict.Decision, verdict.Reason));
            Assert.False(VoiceSession.ThumbsUpAnswers(verdict.Reason));
        }
    }

    /// <summary>28 Dec 2026: the risk words are whole words, so names that only start like one run as before.</summary>
    [Theory]
    [InlineData("Installed apps")]
    [InlineData("Shared with me")]
    [InlineData("Allowance")]
    [InlineData("Wireless")]
    public void Names_that_only_start_like_a_risk_word_run(string name) =>
        Assert.Equal(GateDecision.Run, Gate.Decide(Command(IntentAction.Invoke, 1, false, new IntentTarget("c1", name, "Button", "App"))));

    [Fact]
    public void Closing_a_window_or_a_tab_always_asks()
    {
        foreach (var exact in (bool[])[false, true])
        {
            Assert.Equal(GateDecision.Ask, Gate.Decide(Command(IntentAction.CloseWindow, 1, exact)));
            Assert.Equal(GateDecision.Ask, Gate.Decide(Command(IntentAction.PressKeys, 1, exact, args: new JsonObject { ["keys"] = new JsonArray("ctrl", "w") })));
            Assert.Equal(GateDecision.Ask, Gate.Decide(Command(IntentAction.Invoke, 1, exact, new IntentTarget("c1", "Close", "Button", "App"))));
        }
    }

    [Theory]
    [InlineData(0.74, GateDecision.Ask)]
    [InlineData(0.60, GateDecision.Ask)]
    [InlineData(0.59, GateDecision.Drop)]
    [InlineData(0.10, GateDecision.Drop)]
    [InlineData(0.86, GateDecision.Run)]
    public void A_command_it_is_not_sure_of_asks_or_does_nothing(double confidence, GateDecision expected)
    {
        // What it acts on is only the nearest match to what was heard. Named as heard, it runs from 0.60 (30 Dec 2026).
        Assert.Equal(expected, Gate.Decide(Command(IntentAction.Scroll, confidence, exact: false, args: new JsonObject { ["match_score"] = 0.9 })));
        Assert.Equal(confidence >= 0.60 ? GateDecision.Run : GateDecision.Drop, Gate.Decide(Command(IntentAction.Scroll, confidence, exact: false)));
    }

    [Theory]
    [InlineData(AppCapabilityAccessStatus.Allowed, null, DevicePermission.Allowed)]
    [InlineData(AppCapabilityAccessStatus.UserPromptRequired, null, DevicePermission.Allowed)]
    [InlineData(AppCapabilityAccessStatus.DeniedByUser, null, DevicePermission.TurnedOff)]
    [InlineData(AppCapabilityAccessStatus.DeniedBySystem, null, DevicePermission.TurnedOff)] // the switch for all users of this PC
    [InlineData(AppCapabilityAccessStatus.DeniedBySystem, 2, DevicePermission.BlockedByCompany)]
    [InlineData(AppCapabilityAccessStatus.DeniedByUser, 2, DevicePermission.BlockedByCompany)]
    [InlineData(AppCapabilityAccessStatus.DeniedByUser, 1, DevicePermission.TurnedOff)]
    [InlineData(AppCapabilityAccessStatus.NotDeclaredByApp, null, DevicePermission.Unknown)]
    public void What_windows_says_in_words(AppCapabilityAccessStatus status, int? rule, DevicePermission expected) => Assert.Equal(expected, DevicePermissions.Judge(status, rule));

    [Fact]
    public void Windows_answers_without_opening_anything()
    {
        // Whatever it is on this PC, it is an answer.
        Assert.NotEqual(DevicePermission.Unknown, DevicePermissions.Microphone);
        Assert.NotEqual(DevicePermission.Unknown, DevicePermissions.Camera);
    }

    private static Intent Command(IntentAction action, double confidence, bool exact, IntentTarget? target = null, JsonObject? args = null)
    {
        args ??= [];
        if (exact) args[SafetyGate.ExactPhraseArg] = true;
        return new Intent
        {
            TMs = 1, IntentId = 1, UtteranceId = 1, SnapshotId = 1, Source = IntentSource.Speech, Kind = IntentKind.Command, Action = action, Target = target,
            Args = args, Confidence = confidence, TStartMs = 0, TEndMs = 1,
        };
    }
}
