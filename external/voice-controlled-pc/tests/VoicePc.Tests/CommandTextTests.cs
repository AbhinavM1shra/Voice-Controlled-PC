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
        Assert.That(CommandText.Title(Command("open chrome,", "app.open", ("app", "google chrome"))), Is.EqualTo("Open Google Chrome"));
        Assert.That(CommandText.Title(Command("open chrome", "app.open", ("app", "chrome")), app => app == "chrome" ? "Google Chrome" : null),
            Is.EqualTo("Open Google Chrome"));
        Assert.That(CommandText.Title(Command("click save", "element.click", ("element", "save"))), Is.EqualTo("Click “save”"));
        Assert.That(CommandText.Title(Command("press control s", "keys.press", ("keys", "control s"))), Is.EqualTo("Press Control S"));
    }

    [Test]
    public void OptionalPartsAndFallbacksFollowTheSlots()
    {
        Assert.That(CommandText.Title(Command("minimise the window", "window.minimize")), Is.EqualTo("Minimise the window"));
        Assert.That(CommandText.Title(Command("minimise word", "window.minimize", ("app", "word"))), Is.EqualTo("Minimise Word"));
        Assert.That(CommandText.Title(Command("scroll down", "scroll", ("direction", "down"))), Is.EqualTo("Scroll down"));
        Assert.That(CommandText.Title(Command("scroll down 3", "scroll", ("direction", "down"), ("count", "3"))), Is.EqualTo("Scroll down × 3"));
        Assert.That(CommandText.Title(Command("double click", "element.double_click")), Is.EqualTo("Double-click here"));
        Assert.That(CommandText.Title(Command("double click 12", "element.double_click", ("number", "12"))), Is.EqualTo("Double-click 12"));
        Assert.That(CommandText.Title(Command("open settings", "settings.open")), Is.EqualTo("Open settings"));
        Assert.That(CommandText.Title(Command("open bluetooth settings", "settings.open", ("setting", "bluetooth"))), Is.EqualTo("Open Bluetooth settings"));
    }

    [Test]
    public void OtherRoutesUseTheWordsAsSpoken()
    {
        Assert.That(CommandText.Title(Command("Scroll to the bottom.", "scroll.edge")), Is.EqualTo("Scroll to the bottom"));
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
