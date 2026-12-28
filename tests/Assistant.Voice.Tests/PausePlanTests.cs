using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Voice.Tests.Support;

namespace Assistant.Voice.Tests;

/// <summary>23 Dec 2026 (act.pause_plans): the words that hold a running plan and go on with it, and the bar's lines.</summary>
public class PausePlanTests
{
    [Theory]
    [InlineData("pause", 0.95, true, false, true)]
    [InlineData("Hold on.", 0.90, true, false, true)]
    [InlineData("wait", 0.70, true, false, true)]
    [InlineData("pause", 0.95, false, false, false)] // no plan: the music's
    [InlineData("wait", 0.95, true, true, false)]    // a question waits: that is a no
    [InlineData("pause", 0.30, true, false, false)]
    [InlineData("pause the music", 0.95, true, false, false)]
    [InlineData("pause listening", 0.95, true, false, false)]
    [InlineData("stop", 0.95, true, false, false)]
    public void Only_pause_words_alone_while_a_plan_runs_skip_the_queue(string said, double confidence, bool planning, bool asking, bool expected) =>
        Assert.Equal(expected, VoiceSession.PausesAtOnce(Fixtures.Speech(said, confidence), planning, asking, new VoiceOptions()));

    [Theory]
    [InlineData("continue", true)]
    [InlineData("Carry on.", true)]
    [InlineData("keep going", true)]
    [InlineData("resume", true)]
    [InlineData("continue typing hello", false)]
    [InlineData("resume listening", false)]
    [InlineData("pause", false)]
    public void Only_continue_words_alone_go_on(string said, bool expected) => Assert.Equal(expected, VoiceSession.IsContinueWords(said));

    [Theory]
    [InlineData("hold on", false)]
    [InlineData("wait a second", false)]
    [InlineData("wait", false)]
    [InlineData("pause", null)] // a plan's question is held by it; for any other it is no answer
    public void Asking_for_time_answers_a_question_with_no(string said, bool? expected) => Assert.Equal(expected, VoiceSession.YesOrNo(said));

    [Theory]
    [InlineData("cheap flights to delhi", "Search “cheap flights to delhi”")]
    [InlineData("github.com", "Go to github.com")]
    public void A_web_search_in_one_step_has_its_own_title(string web, string title)
    {
        var intent = VoiceSession.Pressed(IntentAction.Open, new JsonObject { ["web"] = web, ["app"] = "chrome" }, 1, 1, 0);
        Assert.Equal(title, BarFeed.Title(intent));
    }
}
