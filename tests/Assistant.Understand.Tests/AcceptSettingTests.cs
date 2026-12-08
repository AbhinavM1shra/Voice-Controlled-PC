using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// UnderstandPipeline.Accept: a setting that was not said (Block 11's bar buttons, later keys and
/// switches) moves Part 2's state just as the spoken phrase does.
/// </summary>
public class AcceptSettingTests
{
    private static Intent Setting(IntentAction action, JsonObject args) => new()
    {
        TMs = 1, IntentId = 9, UtteranceId = 1, SnapshotId = 1, Source = IntentSource.Pointer, Kind = IntentKind.Command,
        Action = action, Target = null, Args = args, Confidence = 1, TStartMs = 1, TEndMs = 1,
    };

    [Fact]
    public void Command_mode_from_a_button_lasts_until_focus_moves_as_if_said()
    {
        var run = new Run(); // Outlook with a text field: dictation mode
        Assert.Equal(Mode.Dictation, run.Pipeline.State.ListeningMode(run.Screen.Current));

        Assert.True(run.Pipeline.Accept(Setting(IntentAction.SetMode, new JsonObject { ["mode"] = "command" }), run.Screen.Current));

        Assert.Equal(Mode.Command, run.Pipeline.State.ListeningMode(run.Screen.Current));
        Assert.Equal(IntentKind.None, run.Say("thanks for the update | 0.95").Intent!.Kind); // not typed: command mode
        run.Screen.Focus(FakeApp.Word);
        Assert.Equal(IntentAction.TypeText, run.Say("thanks for the update | 0.95").Intent!.Action);
    }

    [Fact]
    public void Default_mode_from_a_button_lets_focus_decide_again()
    {
        var run = new Run();
        run.Say("command mode | 0.95");

        run.Pipeline.Accept(Setting(IntentAction.SetMode, new JsonObject { ["mode"] = "default" }), run.Screen.Current);

        Assert.Null(run.Pipeline.State.ChosenMode);
        Assert.Equal(Mode.Dictation, run.Pipeline.State.ListeningMode(run.Screen.Current));
    }

    [Fact]
    public void Wake_from_a_button_ends_sleep()
    {
        var run = new Run();
        run.Say("pause listening | 0.95");
        Assert.Equal(RouterMode.Sleep, run.Pipeline.State.Mode);

        run.Pipeline.Accept(Setting(IntentAction.SetMode, new JsonObject { ["mode"] = "listening" }), run.Screen.Current);

        Assert.Equal(RouterMode.Normal, run.Pipeline.State.Mode);
    }

    [Fact]
    public void Anything_but_a_setting_is_left_alone()
    {
        var run = new Run();
        var before = run.Pipeline.State.ListeningMode(run.Screen.Current);

        Assert.False(run.Pipeline.Accept(Setting(IntentAction.OpenApp, new JsonObject { ["app"] = "notepad" }), run.Screen.Current));
        Assert.False(run.Pipeline.Accept(Setting(IntentAction.Stop, []), run.Screen.Current));

        Assert.Equal(before, run.Pipeline.State.ListeningMode(run.Screen.Current));
        Assert.Empty(run.Pipeline.State.RecentCommands);
    }
}
