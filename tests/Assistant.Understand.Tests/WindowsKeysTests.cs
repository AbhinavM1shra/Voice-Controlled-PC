using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: the desktop, windows side by side, the Start menu, a picture of the screen, locking: Windows' own keys, by name.</summary>
public class WindowsKeysTests
{
    private static Intent Say(string said)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        return run.Say($"{said} | 0.95").Intent!;
    }

    [Theory]
    [InlineData("show the desktop", "win+d")]
    [InlineData("go to the desktop", "win+d")]
    [InlineData("minimise all windows", "win+d")]
    [InlineData("snap left", "win+left")]
    [InlineData("put this window on the right", "win+right")]
    [InlineData("task view", "win+tab")]
    [InlineData("show all my windows", "win+tab")]
    [InlineData("open the start menu", "win")]
    [InlineData("take a screenshot", "shift+win+s")]
    [InlineData("lock my laptop", "win+l")]
    [InlineData("lock the screen", "win+l")]
    [InlineData("go forward", "alt+right")]
    [InlineData("page down", "page_down")]
    public void Keys_of_windows(string said, string keys)
    {
        var intent = Say(said);
        Assert.Equal((IntentKind.Command, IntentAction.PressKeys), (intent.Kind, intent.Action));
        Assert.Equal(keys, string.Join('+', intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>())));
    }

    [Theory]
    [InlineData("scroll to the bottom", "down")]
    [InlineData("scroll all the way up", "up")]
    public void Scrolling_all_the_way(string said, string direction)
    {
        var intent = Say(said);
        Assert.Equal((IntentAction.Scroll, direction, true), (intent.Action, intent.Args["direction"]!.GetValue<string>(), intent.Args["to_end"]!.GetValue<bool>()));
    }

    [Theory]
    [InlineData("tick the box in the corner of the room")]
    [InlineData("home screens are nice")]
    [InlineData("i took a screenshot")]
    [InlineData("lock the door")]
    public void Other_words_are_none_of_them(string said) => Assert.NotEqual(IntentAction.PressKeys, Say(said).Action);

    [Fact]
    public void Locking_is_no_hint_for_the_recogniser() =>
        Assert.DoesNotContain(CommandPhrases.Hotwords(Run.Data.Commands, Mode.Command), p => p.StartsWith("lock", StringComparison.Ordinal));
}
