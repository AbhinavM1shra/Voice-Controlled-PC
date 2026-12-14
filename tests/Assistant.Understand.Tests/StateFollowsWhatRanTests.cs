using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// UnderstandPipeline.Settle: Part 2's own state follows what Block 9 and 10 did with its intent.
/// Live run, 14 Dec 2026: "exit list" heard at 0.76 was asked about, the yes was not taken, but
/// the list had already ended in Part 2, so the next four "exit list" (three at 0.99) were not
/// valid; "pause listening" asked about was asleep before any answer.
/// </summary>
public class StateFollowsWhatRanTests
{
    private static ActionResult Result(Intent intent, ActionStatus status) => new()
    {
        TMs = 1, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action,
        Target = intent.Target, Status = status, Verified = null, Method = ExecMethod.None, StateBefore = null, StateAfter = null,
        Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 0, VerifyMs = 0,
    };

    /// <summary>Word, a numbered list started and run, "milk" typed into item 1.</summary>
    private static Run InANumberedList()
    {
        var run = new Run(FakeApp.Word);
        var start = run.Say("start numbered list | 0.95").Intent!;
        Assert.False(run.Pipeline.Settle(Result(start, ActionStatus.Done))); // ran as made: nothing moves
        run.Say("milk | 0.9");
        return run;
    }

    [Fact]
    public void Exit_list_asked_about_and_never_answered_leaves_the_list_open_so_exit_list_works_again()
    {
        var run = InANumberedList();
        var end = run.Say("exit list | 0.76").Intent!;
        Assert.Equal(IntentAction.ListEnd, end.Action);

        Assert.True(run.Pipeline.Settle(Result(end, ActionStatus.NeedsConfirm)));
        Assert.Equal(ListState.Numbered, run.Pipeline.State.TrackedList);
        Assert.False(run.Pipeline.Settle(Result(end, ActionStatus.Dropped))); // no answer within 10 s

        var again = run.Say("exit list | 0.99");
        Assert.Equal(IntentAction.ListEnd, again.Intent!.Action); // was kind none, not_valid_in_state
    }

    [Fact]
    public void Exit_list_said_yes_to_ends_the_list()
    {
        var run = InANumberedList();
        var end = run.Say("exit list | 0.76").Intent!;
        run.Pipeline.Settle(Result(end, ActionStatus.NeedsConfirm));

        Assert.True(run.Pipeline.Settle(Result(end, ActionStatus.Done)));

        Assert.Equal(ListState.None, run.Pipeline.State.TrackedList);
        Assert.Equal(IntentKind.Dictation, run.Say("next item | 0.95").Intent!.Kind); // no list any more: typed
    }

    [Fact]
    public void Pause_listening_asked_about_keeps_listening_until_the_yes()
    {
        var run = new Run();
        var pause = run.Say("pause listening | 0.70").Intent!;
        Assert.Equal(RouterMode.Sleep, run.Pipeline.State.Mode); // later parts of the same utterance see it

        run.Pipeline.Settle(Result(pause, ActionStatus.NeedsConfirm));
        Assert.Equal(RouterMode.Normal, run.Pipeline.State.Mode);
        Assert.Equal(IntentAction.TypeText, run.Say("thanks for the update | 0.9").Intent!.Action); // still heard meanwhile

        run.Pipeline.Settle(Result(pause, ActionStatus.Done));
        Assert.Equal(RouterMode.Sleep, run.Pipeline.State.Mode);
    }

    [Fact]
    public void A_no_keeps_it_awake()
    {
        var run = new Run();
        var pause = run.Say("pause listening | 0.70").Intent!;
        run.Pipeline.Settle(Result(pause, ActionStatus.NeedsConfirm));

        Assert.False(run.Pipeline.Settle(Result(pause, ActionStatus.Dropped))); // confirm.rejected

        Assert.Equal(RouterMode.Normal, run.Pipeline.State.Mode);
    }

    [Fact]
    public void A_yes_whose_action_is_then_blocked_changes_nothing()
    {
        var run = InANumberedList();
        var end = run.Say("exit list | 0.76").Intent!;
        run.Pipeline.Settle(Result(end, ActionStatus.NeedsConfirm));

        Assert.False(run.Pipeline.Settle(Result(end, ActionStatus.Blocked))); // focus_changed after the yes

        Assert.Equal(ListState.Numbered, run.Pipeline.State.TrackedList);
    }

    [Fact]
    public void A_command_dropped_without_a_question_is_undone_and_one_that_ran_is_kept()
    {
        var run = new Run();
        var dropped = run.Say("command mode | 0.62").Intent!;
        Assert.True(run.Pipeline.Settle(Result(dropped, ActionStatus.Dropped)));
        Assert.Null(run.Pipeline.State.ChosenMode);

        var ran = run.Say("command mode | 0.95").Intent!;
        Assert.False(run.Pipeline.Settle(Result(ran, ActionStatus.Done)));
        Assert.Equal(Mode.Command, run.Pipeline.State.ChosenMode);
    }

    [Fact]
    public void A_command_refused_on_the_voice_console_is_undone()
    {
        var run = InANumberedList();
        var end = run.Say("exit list | 0.95").Intent!;

        Assert.True(run.Pipeline.NotSent(end.IntentId));

        Assert.Equal(ListState.Numbered, run.Pipeline.State.TrackedList);
    }

    [Fact]
    public void A_command_asked_about_gives_the_last_dictation_back_for_scratch_that()
    {
        var run = new Run(); // Outlook, message body
        var typed = run.Say("thanks for the update | 0.9").Intent!;
        var newLine = run.Say("new line | 0.70").Intent!;
        Assert.Equal(IntentAction.NewLine, newLine.Action);
        Assert.Null(run.Pipeline.State.LastDictation); // a command came after it

        run.Pipeline.Settle(Result(newLine, ActionStatus.NeedsConfirm));

        var scratch = run.Say("scratch that | 0.95").Intent!;
        Assert.Equal(IntentAction.Delete, scratch.Action);
        Assert.Equal(typed.IntentId, scratch.Args["intent_id"]!.GetValue<int>());
    }

    [Fact]
    public void A_change_made_while_the_question_waits_is_kept_on_the_yes()
    {
        var run = new Run();
        var pause = run.Say("pause listening | 0.70").Intent!;
        run.Pipeline.Settle(Result(pause, ActionStatus.NeedsConfirm));
        var mode = run.Say("command mode | 0.95").Intent!;
        run.Pipeline.Settle(Result(mode, ActionStatus.Done));

        run.Pipeline.Settle(Result(pause, ActionStatus.Done));

        Assert.Equal(RouterMode.Sleep, run.Pipeline.State.Mode);
        Assert.Equal(Mode.Command, run.Pipeline.State.ChosenMode); // not put back to "focus decides"
    }

    [Fact]
    public void A_bar_button_that_ran_keeps_its_change()
    {
        var run = new Run();
        var command = new Intent
        {
            TMs = 1, IntentId = 900, UtteranceId = 1, SnapshotId = 1, Source = IntentSource.Pointer, Kind = IntentKind.Command,
            Action = IntentAction.SetMode, Target = null, Args = new JsonObject { ["mode"] = "command" }, Confidence = 1, TStartMs = 1, TEndMs = 1,
        };
        run.Pipeline.Accept(command, run.Screen.Current);

        Assert.False(run.Pipeline.Settle(Result(command, ActionStatus.Done)));

        Assert.Equal(Mode.Command, run.Pipeline.State.ChosenMode);
    }
}
