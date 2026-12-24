using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// The panel with the dictated words selects a word and has it typed over (stage 6). Read again on 24 Dec 2026: the window of the last words was brought up
/// for that, as for dictation, although the word was selected in another one, and the Delete key went there.
/// </summary>
public class PanelChangeTests
{
    private const nint Letter = 1, Mail = 2;

    /// <summary>The letter is in front, with the word selected; the last words were said to the mail, which is the only window of its app.</summary>
    private static (FakePlatform Fake, TestExecutor Run) Desktop(nint lastWordsWereFor)
    {
        var fake = new FakePlatform();
        fake.Windows.Add(Mail, 200, "MAIL", "Inbox");
        fake = new FakePlatform { Insertion = new TextInsertion(new NoClipboard()) { KeysHeldWait = TimeSpan.FromMilliseconds(50) } };
        fake.Windows.Add(Mail, 200, "MAIL", "Inbox");
        var run = new TestExecutor(TestExecutor.With((IntentAction.TypeText, new TypeTextHandler(fake.Platform)), (IntentAction.SwitchApp, new FakeHandler((context, _) =>
        {
            context.InFront = new FocusedApp("MAIL", "Mail", "Inbox");
            return Task.FromResult(ActOutcome.Done(ExecMethod.Win32, null));
        }))), options: new ExecutorOptions { WindowOf = _ => lastWordsWereFor });
        fake.Windows.ForegroundHandle = Letter;
        return (fake, run);
    }

    private static Intent Change(string to, nint window)
    {
        var change = Intents.Dictation(to) with { Source = IntentSource.Pointer };
        change.Args["over_selection"] = true;
        change.Args[TypeTextHandler.FixesArg] = new JsonObject { ["intent_id"] = 3, ["longer"] = 0, ["last_char"] = ".", ["window"] = (long)window };
        return change;
    }

    [Theory]
    [InlineData("Buddha")]
    [InlineData("")] // it is taken out: that is the Delete key
    public async Task A_changed_word_stays_in_its_window_whatever_the_last_words_were_for(string to)
    {
        var (fake, run) = Desktop(lastWordsWereFor: Mail);
        using var _ = run;
        var change = Change(to, Letter);
        // "Switch to mail" was the last thing said, and the panel's change carries its number.
        await run.Executor.Run(Intents.Command(IntentAction.SwitchApp) with { UtteranceId = change.UtteranceId });

        var result = await run.Executor.Run(change);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.DoesNotContain(fake.Windows.Calls, c => c.StartsWith("BringToFront", StringComparison.Ordinal));
        Assert.Equal(Letter, fake.Windows.ForegroundHandle);
        if (to.Length > 0) Assert.Equal([to], fake.Input.Typed);
        else Assert.Equal(["Delete"], fake.Input.Pressed);
    }

    [Theory]
    [InlineData("Buddha")]
    [InlineData("")]
    public async Task With_another_window_in_front_nothing_is_pressed(string to)
    {
        var (fake, run) = Desktop(lastWordsWereFor: Letter);
        using var _ = run;
        fake.Windows.ForegroundHandle = Mail;

        var result = await run.Executor.Run(Change(to, Letter));

        Assert.Equal((ActionStatus.Blocked, ActionErrors.FocusChanged), (result.Status, result.Error));
        Assert.Empty(fake.Input.Typed);
        Assert.Empty(fake.Input.Pressed);
        Assert.Equal(Mail, fake.Windows.ForegroundHandle);
    }

    /// <summary>The log of an installed copy says that it has no words. What was clicked has a name, such as a person's in a list, and so has a window.</summary>
    [Fact]
    public void The_log_of_the_app_has_no_names()
    {
        var result = new ActionResult
        {
            TMs = 1, IntentId = 1, UtteranceId = 1, SnapshotId = 1, Action = IntentAction.Invoke, Status = ActionStatus.Done,
            Error = null, Method = ExecMethod.UiAutomation, Sensitive = false, StateBefore = null, StateAfter = null, Undo = null, Verified = true, ExecMs = 1, VerifyMs = 1,
            Target = new IntentTarget("c7", "Rahul Sharma", "ListItem", "Mail"),
            Say = new SayMessage(SayKeys.InvokeDone, new JsonObject { ["name"] = "Rahul Sharma" }),
        };
        string[] notes = ["started mail.exe: \"Rahul Sharma - Inbox\" is in front"];

        var kept = ActLog.Line(result, null, notes, keepsNames: true).ToJsonString();
        var app = ActLog.Line(result, null, notes, keepsNames: false).ToJsonString();

        Assert.Contains("Rahul", kept);
        Assert.DoesNotContain("Rahul", app);
        Assert.Contains("started mail.exe", app);
        Assert.Contains("c7", app);
    }

    private sealed class NoClipboard : IClipboard
    {
        public uint Sequence => 1;
        public object? Save() => null;
        public bool SetText(string text, bool passing) => false;
        public bool Restore(object saved, uint onlyIf) => false;
    }
}
