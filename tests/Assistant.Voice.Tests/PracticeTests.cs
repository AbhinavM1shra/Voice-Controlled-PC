using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Voice.Tests;

/// <summary>Practice (24 Dec 2026): what is said while the user learns never does something in another window.</summary>
public class PracticeTests
{
    [Theory]
    [InlineData(IntentAction.OpenApp)]
    [InlineData(IntentAction.SwitchApp)]
    [InlineData(IntentAction.Open)]
    [InlineData(IntentAction.CloseWindow)]
    [InlineData(IntentAction.MinimizeWindow)]
    [InlineData(IntentAction.PressKeys)]
    [InlineData(IntentAction.GoBack)]
    [InlineData(IntentAction.SystemSet)]
    [InlineData(IntentAction.Cut)]
    [InlineData(IntentAction.Paste)]
    public void What_leaves_the_window_is_never_done(IntentAction action)
    {
        Assert.NotNull(PracticeRules.WhyNot(action, oursIsInFront: true));
        Assert.NotNull(PracticeRules.WhyNot(action, oursIsInFront: false));
    }

    [Theory]
    [InlineData(IntentAction.Invoke)]
    [InlineData(IntentAction.Toggle)]
    [InlineData(IntentAction.ClickNumber)]
    [InlineData(IntentAction.ClickPoint)]
    [InlineData(IntentAction.TypeText)]
    [InlineData(IntentAction.ShowNumbers)]
    [InlineData(IntentAction.Undo)]
    [InlineData(IntentAction.Redo)]
    public void What_stays_in_it_is_done_only_while_it_is_in_front(IntentAction action)
    {
        Assert.Null(PracticeRules.WhyNot(action, oursIsInFront: true));
        Assert.NotNull(PracticeRules.WhyNot(action, oursIsInFront: false));
    }

    /// <summary>These act on whatever window is at the point, and dictation goes back to the window it was spoken at.</summary>
    [Fact]
    public void A_point_or_words_of_another_window_are_not_done()
    {
        foreach (var action in (IntentAction[])[IntentAction.ClickPoint, IntentAction.ScrollPoint]) Assert.NotNull(PracticeRules.WhyNot(action, oursIsInFront: true, pointIsOurs: false));
        Assert.NotNull(PracticeRules.WhyNot(IntentAction.TypeText, oursIsInFront: true, spokenAtOurs: false));
        Assert.Null(PracticeRules.WhyNot(IntentAction.PauseListening, false, false, false));
    }

    /// <summary>An action that is added later is not done in practice until somebody has thought about it.</summary>
    [Fact]
    public void Every_other_action_is_left_out()
    {
        var done = Enum.GetValues<IntentAction>().Where(a => PracticeRules.WhyNot(a, true) is null).ToList();
        Assert.Equal(24, done.Count);
        Assert.Equal([IntentAction.AskUser, IntentAction.None, IntentAction.PauseListening, IntentAction.SetMode, IntentAction.Stop], done.Where(a => PracticeRules.WhyNot(a, false) is null).OrderBy(a => a.ToString()));
    }

    [Fact]
    public void What_was_heard_is_told_by_what_it_would_do()
    {
        Assert.Equal((PracticeKind.Opens, "word", "Would open Word"), Told("open word", Intent(IntentAction.OpenApp, new JsonObject { ["app"] = "word" })));
        Assert.Equal((PracticeKind.Clicks, "Bold", "Would click Bold"), Told("click bold", Intent(IntentAction.Invoke, [], "Bold")));
        Assert.Equal(PracticeKind.Clicks, Told("two", Intent(IntentAction.ClickNumber, new JsonObject { ["number"] = 2 }, "Italic")).Kind);
        Assert.Equal(PracticeKind.ShowsNumbers, Told("show numbers", Intent(IntentAction.ShowNumbers, [])).Kind);
        var typed = Told("um let's meet friday", Intent(IntentAction.TypeText, new JsonObject { ["text"] = "Let’s meet Friday." }, kind: IntentKind.Dictation));
        Assert.Equal((PracticeKind.Types, "Let’s meet Friday."), (typed.Kind, typed.What));
        Assert.Equal((PracticeKind.Nothing, "", "Did nothing"), Told("open wood", Intent(IntentAction.None, [], kind: IntentKind.None)));
        Assert.Equal(PracticeKind.Yes, Told("yes please", Intent(IntentAction.None, [], kind: IntentKind.None)).Kind);
        Assert.Equal(PracticeKind.No, Told("no").Kind);
        Assert.Equal(PracticeKind.Other, Told("go to sleep", Intent(IntentAction.PauseListening, [])).Kind);

        static (PracticeKind Kind, string What, string Did) Told(string heard, params Intent[] intents)
        {
            var told = PracticeRules.Of(heard, intents, acts: false, VoiceSession.YesOrNo(heard));
            Assert.Equal(heard, told.Text);
            return (told.Kind, told.What, told.Did);
        }
    }

    private static Intent Intent(IntentAction action, JsonObject args, string? target = null, IntentKind kind = IntentKind.Command) => new()
    {
        TMs = 1, IntentId = 1, UtteranceId = 1, SnapshotId = 1, Source = IntentSource.Speech, Kind = kind, Action = action, Target = target is null ? null : new IntentTarget("c1", target, "Button", "App"),
        Args = args, Confidence = 1, TStartMs = 0, TEndMs = 1,
    };
}
