using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>27 Dec 2026, 15:21:29: after "show numbers" the next words were not understood.</summary>
public class NumberSaidTests
{
    private static Run Shown(bool dictation = false)
    {
        var run = new Run(FakeApp.Outlook);
        run.Pipeline.NumbersShown = () => true;
        run.Say(dictation ? "dictation mode | 0.95" : "command mode | 0.95");
        return run;
    }

    [Theory]
    [InlineData("three")]
    [InlineData("Three.")]
    [InlineData("3")]
    [InlineData("number three")]
    [InlineData("Number three.")]
    [InlineData("click three")]
    [InlineData("click number three")]
    [InlineData("press number three")]
    [InlineData("three please")]
    [InlineData("uh, number three")]
    public void Each_way_to_say_a_number_clicks_it(string said)
    {
        foreach (var dictation in (bool[])[false, true])
        {
            var (_, intent) = Shown(dictation).Say($"{said} | 0.74");
            Assert.Equal((IntentKind.Command, IntentAction.ClickNumber, 3, "c3"), (intent!.Kind, intent.Action, intent.Args["number"]!.GetValue<int>(), intent.Target!.ControlId));
        }
    }

    [Theory]
    [InlineData("for", 4)] // how the recogniser writes four and two
    [InlineData("to", 2)]
    [InlineData("twenty two", 22)]
    [InlineData("Number twenty-two", 22)]
    [InlineData("one hundred and five", 105)]
    public void Also_as_the_recogniser_writes_them(string said, int number) => Assert.Equal(number, NumberSaid.In(said));

    [Theory]
    [InlineData("three friends came")]
    [InlineData("show numbers")]
    [InlineData("hide numbers")]
    [InlineData("scroll down three")]
    [InlineData("number")]
    [InlineData("the")]
    [InlineData("open three windows")]
    [InlineData("")]
    public void Anything_else_stays_what_it_is(string said) => Assert.Null(NumberSaid.In(said));

    [Fact]
    public void A_number_that_is_not_there_says_so()
    {
        var (_, intent) = Shown().Say("number ninety nine | 0.9");
        Assert.Equal((IntentKind.None, CommandEngine.ReasonNoSuchNumber, 99), (intent!.Kind, intent.Args["reason"]!.GetValue<string>(), intent.Args["number"]!.GetValue<int>()));
    }

    /// <summary>Without the numbers nothing is different: "number three" is no command, and in dictation "three" is typed.</summary>
    [Fact]
    public void Without_numbers_on_the_screen_it_is_as_before()
    {
        var run = Shown();
        run.Pipeline.NumbersShown = () => false;
        Assert.Equal(IntentKind.None, run.Say("number three | 0.9").Intent!.Kind);
        run.Say("dictation mode | 0.95");
        Assert.Equal(IntentKind.Dictation, run.Say("three | 0.9").Intent!.Kind);
    }

    /// <summary>In the grid a number alone looks closer, and "click" clicks.</summary>
    [Theory]
    [InlineData("number three", true)]
    [InlineData("three", true)]
    [InlineData("click number three", false)]
    public void In_the_grid_a_number_looks_closer(string said, bool zoom)
    {
        var run = Shown();
        var screen = run.Screen.Current with { GridShown = true };
        var speech = new SpeechResult
        {
            TMs = 1, UtteranceId = 7, Text = said, Confidence = 0.9, Words = [], Activation = Activation.HandsFree, EndReason = EndReason.Silence, Profile = Profile.Default, AudioMs = 500, LatencyMs = 100, Model = "test",
        };
        var (_, intent) = run.Process(speech, screen);
        Assert.Equal((IntentAction.ClickNumber, true, zoom), (intent!.Action, intent.Args["grid"]!.GetValue<bool>(), intent.Args["zoom"]!.GetValue<bool>()));
    }
}
