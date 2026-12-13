using NUnit.Framework;
using VoicePc.Feedback;
using VoicePc.Routing;

namespace VoicePc.Tests;

[TestFixture]
public class CommandTextTests
{
    private static CommandRoute Command(string spoken, string id, params (string Slot, string Value)[] slots) =>
        new(TimeSpan.Zero, 1, spoken, RecognitionMode.Command, RouteReason.CommandMode, spoken.ToLowerInvariant(),
            new CommandMatch(id, PhraseTarget.Command, "test", slots.ToDictionary(s => s.Slot, s => s.Value)), 0.9f);

    [Test]
    public void TitlesComeFromTheCommandNotTheRecognisersCasing()
    {
        Assert.That(CommandText.Title(Command("open chrome,", "open_app", ("app", "google chrome"))), Is.EqualTo("Open Google Chrome"));
        Assert.That(CommandText.Title(Command("open chrome", "open_app", ("app", "chrome")), app => app == "chrome" ? "Google Chrome" : null),
            Is.EqualTo("Open Google Chrome"));
        Assert.That(CommandText.Title(Command("click save", "click_control", ("element", "save"))), Is.EqualTo("Click “save”"));
        Assert.That(CommandText.Title(Command("press control s", "press_keys", ("keys", "control s"))), Is.EqualTo("Press Control S"));
    }

    [Test]
    public void OptionalPartsAndFallbacksFollowTheSlots()
    {
        Assert.That(CommandText.Title(Command("minimise the window", "minimize_window")), Is.EqualTo("Minimise the window"));
        Assert.That(CommandText.Title(Command("scroll down", "scroll_down")), Is.EqualTo("Scroll down"));
        Assert.That(CommandText.Title(Command("scroll down 3", "scroll_down", ("number", "3"))), Is.EqualTo("Scroll down × 3"));
        Assert.That(CommandText.Title(Command("click 12", "click_number", ("number", "12"))), Is.EqualTo("Click number 12"));
        Assert.That(CommandText.Title(Command("start numbered list", "list_start_numbered")), Is.EqualTo("Start a numbered list"));
    }

    [Test]
    public void OtherRoutesUseTheWordsAsSpoken()
    {
        Assert.That(CommandText.Title(Command("Scroll to the bottom.", "scroll_to_bottom")), Is.EqualTo("Scroll to the bottom"));
        var unmatched = new CommandRoute(TimeSpan.Zero, 1, "pull up chrome please.", RecognitionMode.Command, RouteReason.CommandMode, "pull up chrome please", null, 0.9f);
        Assert.That(CommandText.Title(unmatched), Is.EqualTo("Pull up chrome please"));
        var text = new DictationTextRoute(TimeSpan.Zero, 1, "review the budget", RecognitionMode.Dictation, RouteReason.Dictation);
        Assert.That(CommandText.Title(text), Is.EqualTo("Type “review the budget”"));
        Assert.That(CommandText.Title(ControlAction.AutoMode), Is.EqualTo("Default mode"));
    }

    [Test]
    public void LongTextIsShortenedAtAWord()
    {
        Assert.That(CommandText.Shorten("we will review the budget for the coming quarter", 20), Is.EqualTo("we will review the…"));
        Assert.That(CommandText.Shorten("short", 20), Is.EqualTo("short"));
    }

    [TestCase("(minimize|minimise) {app}", "minimize <app>")]
    [TestCase("scroll {direction} [{count}] [times]", "scroll <direction> [<count>]")]
    [TestCase("switch to (default|auto) mode", "switch to default mode")]
    [TestCase("delete [the] last {count} words", "delete last <count> words")]
    [TestCase("snap {app} [to [the]] {direction}", "snap <app> <direction>")]
    [TestCase("turn off (microphone|mic)", "turn off microphone")]
    [TestCase("what can I say", "what can I say")]
    public void PhrasePatternsReadAsTheyAreSaid(string pattern, string shown)
    {
        Assert.That(PhraseDisplay.Format(pattern), Is.EqualTo(shown));
    }
}
