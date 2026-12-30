using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>28 Dec 2026: "type hello and press enter" is a text and a key, not the text "hello and press enter".</summary>
public class TypeThenPressTests
{
    private static string Said(string words, Action<Run>? before = null)
    {
        var run = new Run();
        run.Say("command mode | 0.95");
        before?.Invoke(run);
        var results = run.Pipeline.ProcessAll(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{words} | 0.95"), run.Screen.Current);
        return string.Join(" / ", results.Select(r => r.intent!).Select(i => i.Action switch
        {
            IntentAction.TypeText => $"type {i.Args["text"]}",
            IntentAction.PressKeys => $"press {string.Join('+', i.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()))}",
            IntentAction.Invoke or IntentAction.Toggle => $"click {i.Target!.Name}",
            IntentAction.OpenApp => $"open {i.Args["app"]}",
            _ => $"{i.Kind} {i.Action}",
        }));
    }

    [Theory]
    [InlineData("type hello and press enter", "type Hello / press enter")]
    [InlineData("type hello world then hit tab", "type Hello world / press tab")]
    [InlineData("type hello, press enter", "type Hello / press enter")]
    [InlineData("type salt and pepper and press enter", "type Salt and pepper / press enter")]
    [InlineData("type hello and press control s", "type Hello / press ctrl+s")]
    [InlineData("type see you at five and click send", "type See you at five / click Send")]
    [InlineData("type hello and press enter then open notepad", "type Hello / press enter / open notepad")]
    [InlineData("type dear sam, press enter, type thanks", "type Dear sam / press enter / type Thanks.")]
    public void The_text_ends_where_something_is_pressed(string words, string does) => Assert.Equal(does, Said(words));

    [Theory]
    [InlineData("type press enter to go on", "type Press enter to go on.")]
    [InlineData("type hello and press enter to go on", "type Hello and press enter to go on.")]
    [InlineData("type the word and type of it", "type The word and type of it.")]
    [InlineData("type they press hard and hit the ball", "type They press hard and hit the ball.")]
    [InlineData("literal hello and press enter", "type Hello and press enter.")]
    [InlineData("type hello", "type Hello.")]
    public void Any_other_text_stays_whole(string words, string does) => Assert.Equal(does, Said(words));

    [Fact]
    public void While_dictating_type_types_every_word() =>
        Assert.Equal("type Hello and press enter.", Said("type hello and press enter", run => run.Say("dictation mode | 0.95")));
}
