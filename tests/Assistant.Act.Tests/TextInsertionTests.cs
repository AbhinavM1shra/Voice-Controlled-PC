using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Dictation into apps (20 Dec 2026): long text is pasted and the clipboard put back, nothing is
/// typed at the desktop, and the window the user spoke at is brought back first.
/// </summary>
public class TextInsertionTests
{
    private const string Long = "This is a longer dictation that goes in as one paste.";

    /// <summary>A clipboard in memory: what it holds, and what the app in front read when Ctrl+V came.</summary>
    internal sealed class FakeClipboard : IClipboard
    {
        private readonly Lock _gate = new();
        public string Text { get; private set; } = "the user's own";
        public uint Sequence { get; private set; } = 10;
        public bool CanSave { get; set; } = true;
        public bool Busy { get; set; }
        public bool? LastPassing { get; private set; }

        public object? Save() => CanSave ? Text : null;

        public bool SetText(string text, bool passing)
        {
            if (Busy) return false;
            LastPassing = passing;
            Change(text);
            return true;
        }

        public bool Restore(object saved, uint onlyIf)
        {
            if (Sequence != onlyIf) return false;
            Change((string)saved);
            return true;
        }

        /// <summary>Another app copies something.</summary>
        public void Change(string text)
        {
            lock (_gate)
            {
                Text = text;
                Sequence++;
            }
        }
    }

    private static (FakePlatform Fake, FakeClipboard Clipboard, List<string> Pasted) Set(Func<FakeClipboard, TextInsertion>? make = null)
    {
        var clipboard = new FakeClipboard();
        var fake = new FakePlatform { Insertion = make?.Invoke(clipboard) ?? Quick(clipboard) };
        var pasted = new List<string>();
        fake.Input.OnPress = chord =>
        {
            if (chord[^1] != Key.V) return;
            pasted.Add(clipboard.Text);
            (fake.Tree.Focused as FakeUiElement)?.Editor?.Type(clipboard.Text);
        };
        return (fake, clipboard, pasted);
    }

    private static TextInsertion Quick(IClipboard clipboard) => new(clipboard)
    {
        RestoreAfter = TimeSpan.FromMilliseconds(40),
        RemoteRestoreAfter = TimeSpan.FromMilliseconds(120),
        RemotePasteDelay = TimeSpan.FromMilliseconds(20),
        BetweenPastes = TimeSpan.FromMilliseconds(5),
        KeysHeldWait = TimeSpan.FromMilliseconds(200),
    };

    private static Task<ActOutcome> Type(FakePlatform fake, string text, nint startWindow = 0) =>
        new TypeTextHandler(fake.Platform).ExecuteAsync(new ActContext(Intents.Dictation(text), fake.Screen, TimeProvider.System) { StartWindow = startWindow }, default);

    [Fact]
    public async Task Long_text_is_pasted_and_the_clipboard_comes_back()
    {
        var (fake, clipboard, pasted) = Set();

        var outcome = await Type(fake, Long);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(Long.Length, outcome.TextLength);
        Assert.Equal(["Ctrl+V"], fake.Input.Pressed);
        Assert.Equal([Long], pasted);
        Assert.Empty(fake.Input.Typed);
        Assert.True(clipboard.LastPassing);
        await fake.Insertion!.SettledAsync();
        Assert.Equal("the user's own", clipboard.Text);
    }

    [Fact]
    public async Task Short_text_is_typed()
    {
        var (fake, clipboard, _) = Set();

        await Type(fake, "hello world");

        Assert.Equal(["hello world"], fake.Input.Typed);
        Assert.Equal(10u, clipboard.Sequence); // never touched
    }

    [Fact]
    public async Task What_another_app_copies_meanwhile_is_kept()
    {
        var (fake, clipboard, _) = Set();

        await Type(fake, Long);
        clipboard.Change("copied by the user");
        await fake.Insertion!.SettledAsync();

        Assert.Equal("copied by the user", clipboard.Text);
    }

    [Fact]
    public async Task Two_pastes_in_a_row_bring_back_what_was_there_before_the_first()
    {
        var (fake, clipboard, pasted) = Set();

        await Type(fake, Long);
        await Type(fake, Long.ToUpperInvariant());
        await fake.Insertion!.SettledAsync();

        Assert.Equal([Long, Long.ToUpperInvariant()], pasted);
        Assert.Equal("the user's own", clipboard.Text);
    }

    [Theory]
    [InlineData(false, false)] // something that could not be put back
    [InlineData(true, true)]   // another app holds it open
    public async Task A_clipboard_that_cannot_be_used_means_typing(bool canSave, bool busy)
    {
        var (fake, clipboard, _) = Set();
        clipboard.CanSave = canSave;
        clipboard.Busy = busy;

        await Type(fake, Long);

        Assert.Equal([Long], fake.Input.Typed);
        Assert.Empty(fake.Input.Pressed);
        Assert.Equal("the user's own", clipboard.Text);
    }

    [Fact]
    public async Task A_password_is_never_put_on_the_clipboard()
    {
        var (fake, clipboard, _) = Set();
        fake.Body.IsPassword = true;

        await Type(fake, Long);

        Assert.Equal([Long], fake.Input.Typed);
        Assert.Equal(10u, clipboard.Sequence);
    }

    [Theory]
    [InlineData("WindowsTerminal", "Ctrl+Shift+V")]
    [InlineData("powershell", "Ctrl+Shift+V")]
    [InlineData("javaw", "Ctrl+V")]
    [InlineData("WINWORD", "Ctrl+V")]
    public void Terminals_paste_with_shift(string process, string chord) => Assert.Equal(chord, string.Join('+', TextInsertion.Chord(process)));

    [Fact]
    public void The_lists_decide_for_their_apps()
    {
        var insertion = new TextInsertion(new FakeClipboard()) { PasteAlwaysIn = new HashSet<string> { "slack" }, PasteNeverIn = new HashSet<string> { "mintty" } };
        Assert.True(insertion.ShouldPaste("hi", "slack"));
        Assert.False(insertion.ShouldPaste("hi", "notepad"));
        Assert.True(insertion.ShouldPaste(Long, "notepad"));
        Assert.False(insertion.ShouldPaste(Long, "mintty"));
        Assert.False(new TextInsertion(new FakeClipboard()) { Paste = false }.ShouldPaste(Long, "notepad"));
    }

    [Fact]
    public async Task A_remote_desktop_gets_longer_before_the_clipboard_comes_back()
    {
        var (fake, clipboard, _) = Set();
        var app = new FocusedApp("mstsc.exe", "Remote Desktop", "server");
        fake.Screen = Screens.Outlook() with { FocusedApp = app };
        fake.FocusOtherApp("mstsc", 300, 3);

        await Type(fake, Long);
        await Task.Delay(60);
        Assert.Equal(Long, clipboard.Text); // a local app's would be back by now
        await fake.Insertion!.SettledAsync();

        Assert.Equal("the user's own", clipboard.Text);
    }

    [Fact]
    public async Task Copy_waits_until_the_clipboard_is_the_users_again()
    {
        var (fake, clipboard, _) = Set();
        await Type(fake, Long);

        await new KeysHandler(fake.Platform).ExecuteAsync(fake.Context(Intents.Command(IntentAction.Copy)), default);

        Assert.Equal("the user's own", clipboard.Text);
    }

    [Fact]
    public async Task Text_waits_for_held_keys_to_come_up()
    {
        var (fake, _, pasted) = Set();
        var checks = 0;
        fake.Input.Held = () => checks++ < 8 ? ["alt"] : []; // longer than other actions wait (40 ms)

        var outcome = await Type(fake, Long);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Single(pasted);
    }

    // ---- The desktop and the taskbar ----------------------------------------------------------

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    public async Task At_the_desktop_the_words_go_on_the_clipboard(string shell)
    {
        var (fake, clipboard, _) = Set();
        fake.Windows.Add(5, 500, "explorer", "Program Manager", shell);
        fake.Windows.ForegroundHandle = 5;
        fake.Screen = Screens.Outlook() with { FocusedApp = new FocusedApp("explorer.exe", "File Explorer", "") };

        var outcome = await Type(fake, "hello");

        Assert.Equal(ActionStatus.Blocked, outcome.Status);
        Assert.Equal(SayKeys.TypedToClipboard, outcome.Say!.Key);
        Assert.Equal("hello", clipboard.Text);
        Assert.False(clipboard.LastPassing); // an ordinary copy: the user will paste it
        Assert.Empty(fake.Input.Typed);
    }

    [Theory]
    [InlineData("explorer", "Progman", "Edit", false)]         // renaming a file on the desktop
    [InlineData("explorer", "CabinetWClass", "", false)]       // a folder window
    [InlineData("chrome", "WorkerW", "", false)]               // another app using the class name
    [InlineData("explorer", "Progman", "SysListView32", true)]
    public void Only_the_shell_itself_takes_no_text(string process, string windowClass, string focused, bool shell) =>
        Assert.Equal(shell, TextInsertion.IsShell(1, process, windowClass, focused));

    [Fact]
    public void No_window_takes_no_text() => Assert.True(TextInsertion.IsShell(0, "", "", ""));

    // ---- Back to the window the user spoke at ---------------------------------------------------

    [Fact]
    public async Task Another_app_in_front_is_left_for_the_window_spoken_at()
    {
        var (fake, _, _) = Set();
        fake.FocusOtherApp();

        var outcome = await Type(fake, "hello", startWindow: 1);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Contains("BringToFront:1", fake.Windows.Calls);
        Assert.Equal(["hello"], fake.Input.Typed);
    }

    [Fact]
    public async Task Without_a_known_window_the_apps_only_window_is_used()
    {
        var (fake, _, _) = Set();
        fake.FocusOtherApp();

        Assert.Equal(ActionStatus.Done, (await Type(fake, "hello")).Status);
        Assert.Equal((nint)1, fake.Windows.ForegroundHandle);
    }

    [Fact]
    public async Task When_the_window_cannot_come_back_nothing_is_typed()
    {
        var (fake, _, _) = Set();
        fake.FocusOtherApp();
        fake.Windows.BringToFrontWorks = false;

        var outcome = await Type(fake, "hello", startWindow: 1);

        Assert.Equal(ActionErrors.FocusChanged, outcome.Error);
        Assert.Empty(fake.Input.Typed);
    }

    [Fact]
    public async Task A_dialog_of_the_same_app_keeps_the_text()
    {
        var (fake, _, _) = Set();
        fake.Windows.Add(9, 100, "OUTLOOK", "Find", "#32770");
        fake.Windows.Owners[9] = 1;
        fake.Windows.ForegroundHandle = 9;

        Assert.Equal(ActionStatus.Done, (await Type(fake, "hello", startWindow: 1)).Status);
        Assert.Equal((nint)9, fake.Windows.ForegroundHandle);
    }

    [Fact]
    public async Task Another_window_of_the_same_app_is_left_for_the_one_spoken_at()
    {
        var (fake, _, _) = Set();
        fake.Windows.Add(9, 100, "OUTLOOK", "Another message", "rctrl_renwnd32");
        fake.Windows.ForegroundHandle = 9;

        await Type(fake, "hello", startWindow: 1);

        Assert.Equal((nint)1, fake.Windows.ForegroundHandle);
    }

    [Fact]
    public async Task With_return_off_it_is_blocked_as_before()
    {
        var (fake, _, _) = Set(c => new TextInsertion(c) { ReturnToApp = false });
        fake.FocusOtherApp();

        Assert.Equal(ActionErrors.FocusChanged, (await Type(fake, "hello", startWindow: 1)).Error);
        Assert.DoesNotContain(fake.Windows.Calls, c => c.StartsWith("BringToFront"));
    }

    [Fact]
    public async Task After_a_step_that_may_open_a_window_dictation_stays_where_it_is()
    {
        // "new window" then typing, in one utterance: the new window is the one meant.
        var (fake, _, _) = Set();
        fake.Windows.Add(9, 100, "OUTLOOK", "New message", "rctrl_renwnd32");
        var open = new FakeHandler((_, _) =>
        {
            fake.Windows.ForegroundHandle = 9;
            return Task.FromResult(ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.PasteDone)));
        });
        using var test = new TestExecutor(
            TestExecutor.With((IntentAction.PressKeys, open), (IntentAction.TypeText, new TypeTextHandler(fake.Platform))),
            options: new ExecutorOptions { WindowOf = _ => 1 });
        var press = Intents.Command(IntentAction.PressKeys);

        await test.Executor.Run(press);
        var typed = await test.Executor.Run(Intents.Dictation("hello") with { UtteranceId = press.UtteranceId });

        Assert.Equal(ActionStatus.Done, typed.Status);
        Assert.Equal((nint)9, fake.Windows.ForegroundHandle);
    }
}
