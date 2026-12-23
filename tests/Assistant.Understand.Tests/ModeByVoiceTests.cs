using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// routing.mode_follows_focus: false (21 Dec 2026, the shipped setting): command mode from the start, in a text
/// field too; only "dictation mode" / "command mode" switch, and the choice stays when focus moves.
/// </summary>
public class ModeByVoiceTests
{
    private static readonly UnderstandData ByVoice = Run.Data with
    {
        Config = Run.Data.Config with { Routing = Run.Data.Config.Routing with { ModeFollowsFocus = false } },
    };

    private static Run InTextField()
    {
        var run = new Run(data: ByVoice);
        run.Screen.SetFieldFocused(true);
        return run;
    }

    [Fact]
    public void Understand_yaml_turns_the_focus_switch_off() =>
        Assert.False(UnderstandData.Load().Config.Routing.ModeFollowsFocus);

    [Fact]
    public void A_text_field_starts_in_command_mode_and_nothing_is_typed()
    {
        var run = InTextField();
        Assert.Equal(Mode.Command, run.Pipeline.State.ListeningMode(run.Screen.Current));

        var (decision, intent) = run.Say("thanks for the update | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.Invoke, run.Say("click send | 0.95").Intent!.Action);
    }

    [Fact]
    public void Dictation_mode_types_and_stays_when_focus_moves()
    {
        var run = InTextField();
        Assert.Equal(IntentAction.SetMode, run.Say("dictation mode | 0.95").Intent!.Action);
        Assert.Equal(IntentAction.TypeText, run.Say("thanks for the update | 0.95").Intent!.Action);

        run.Screen.Focus(FakeApp.Word);
        var (decision, intent) = run.Say("see you on friday | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentAction.TypeText, intent!.Action);

        run.Screen.SetFieldFocused(false); // no field either: still the mode that was said
        Assert.Equal(Mode.Dictation, run.Pipeline.State.ListeningMode(run.Screen.Current));
    }

    [Fact]
    public void Command_mode_switches_back_and_stays_when_focus_moves()
    {
        var run = InTextField();
        run.Say("dictation mode | 0.95");
        Assert.Equal(IntentAction.SetMode, run.Say("command mode | 0.95").Intent!.Action);

        run.Screen.Focus(FakeApp.Word);
        run.Screen.SetFieldFocused(true);
        var (decision, intent) = run.Say("thanks for the update | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void Default_mode_goes_back_to_command_mode()
    {
        var run = InTextField();
        run.Say("dictation mode | 0.95");
        run.Say("default mode | 0.95");
        Assert.Equal(Mode.Command, run.Pipeline.State.ListeningMode(run.Screen.Current));
    }

    [Fact]
    public void Literal_still_types_in_command_mode_in_a_text_field()
    {
        var (decision, intent) = InTextField().Say("literal thanks for the update | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentAction.TypeText, intent!.Action);
    }
}
