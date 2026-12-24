using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;

namespace Assistant.Act.Tests;

/// <summary>The fence around tests that really click and type (24 Dec 2026): nothing may happen in another program, whatever goes wrong.</summary>
public class FenceTests
{
    private const nint Ours = 1, Other = 2;

    private readonly FakeWindowManager _windows = new() { ForegroundHandle = Ours };
    private readonly FakeInput _input = new();
    private readonly FakeLauncher _launcher = new();
    private readonly FakePointer _pointer = new();
    private readonly FakeUiTree _tree = new();
    private readonly Fence _fence;
    private readonly ActPlatform _platform;
    private readonly List<string> _broke = [];

    public FenceTests()
    {
        _windows.Add(Ours, 100, "Assistant.TestWindow", "Test window");
        _windows.Add(Other, 200, "WINWORD", "Letter");
        _fence = new Fence("Assistant.TestWindow", _windows);
        _fence.Broke += _broke.Add;
        _platform = _fence.Around(new ActPlatform(_tree, _windows, _input, _launcher, new ActTimings()) { Pointer = _pointer });
    }

    [Fact]
    public void In_the_window_everything_is_as_always()
    {
        _platform.Input.Type("hé😀", default);
        _platform.Input.Press(Key.Ctrl, Key.V);
        Assert.Equal(20, _platform.Input.Repeat(20, default, Key.Backspace));
        Assert.True(_platform.Pointer!.Click(10, 10));
        Assert.Equal("hé😀", string.Concat(_input.Typed));
        Assert.Equal(3, _input.Typed.Count); // no half character
        Assert.Equal(21, _input.Pressed.Count);
        Assert.Equal(["Click 10,10"], _pointer.Calls);
        Assert.Null(_fence.Broken);
        Assert.True(_fence.Sent > 0);
    }

    [Fact]
    public void Another_window_in_front_ends_it_for_good()
    {
        _windows.ForegroundHandle = Other;
        Assert.Throws<ActException>(() => _platform.Input.Press(Key.Enter));
        Assert.Contains("WINWORD", Assert.Single(_broke));
        // Also when ours is in front again.
        _windows.ForegroundHandle = Ours;
        Assert.Throws<ActException>(() => _platform.Input.Type("a", default));
        Assert.False(_platform.Pointer!.Click(10, 10));
        Assert.Empty(_input.Pressed);
        Assert.Empty(_input.Typed);
        Assert.Empty(_pointer.Calls);
        Assert.Single(_broke);
    }

    /// <summary>A message that comes to the front in the middle of a word gets not one letter.</summary>
    [Fact]
    public void It_is_looked_at_again_before_every_letter_and_key()
    {
        _input.OnType = _ => _windows.ForegroundHandle = _input.Typed.Count == 3 ? Other : Ours;
        Assert.Throws<ActException>(() => _platform.Input.Type("abcdef", default));
        Assert.Equal("abc", string.Concat(_input.Typed));
    }

    [Fact]
    public void Many_presses_are_looked_at_in_between()
    {
        _input.OnPress = _ => { if (_input.Pressed.Count == 5) _windows.ForegroundHandle = Other; };
        Assert.Throws<ActException>(() => _platform.Input.Repeat(100, default, Key.Backspace));
        Assert.Equal(8, _input.Pressed.Count);
    }

    [Fact]
    public void No_window_in_front_is_another_window()
    {
        // The screen is locked.
        _windows.ForegroundHandle = 0;
        Assert.Throws<ActException>(() => _platform.Input.Press(Key.Enter));
        Assert.NotNull(_fence.Broken);
    }

    [Theory]
    [InlineData(Key.Win)]
    [InlineData(Key.Win, Key.L)]
    [InlineData(Key.Win, Key.D)]
    [InlineData(Key.Alt, Key.Tab)]
    [InlineData(Key.Alt, Key.F4)]
    [InlineData(Key.Ctrl, Key.Escape)]
    [InlineData(Key.Ctrl, Key.Shift, Key.Escape)]
    [InlineData(Key.Ctrl, Key.Alt, Key.Delete)]
    [InlineData(Key.Ctrl, Key.S)]
    [InlineData(Key.Ctrl, Key.O)]
    [InlineData(Key.Ctrl, Key.W)]
    [InlineData(Key.F1)]
    [InlineData(Key.CapsLock)]
    [InlineData(Key.VolumeUp)]
    [InlineData(Key.VolumeMute)]
    [InlineData(Key.MediaPlayPause)]
    [InlineData(Key.BrightnessDown)]
    public void Keys_that_reach_beyond_the_window_are_never_pressed(params Key[] chord)
    {
        Assert.Throws<ActException>(() => _platform.Input.Press(chord));
        Assert.Throws<ActException>(() => _platform.Input.Repeat(3, default, chord));
        Assert.Empty(_input.Pressed);
        // Nothing has gone wrong by that: it only isn't done.
        Assert.Null(_fence.Broken);
    }

    /// <summary>A key that is added later stays outside until somebody has thought about it.</summary>
    [Fact]
    public void Few_keys_are_let_through() => Assert.Equal(16, Enum.GetValues<Key>().Count(k => Fence.StaysInside([k])) - 1);

    [Fact]
    public void Apps_are_not_started_closed_or_arranged()
    {
        Assert.Throws<ActException>(() => _platform.Launcher.Start("notepad.exe", ""));
        foreach (var window in (nint[])[Ours, Other])
        {
            Assert.Throws<ActException>(() => _platform.Windows.PostClose(window));
            Assert.Throws<ActException>(() => _platform.Windows.Minimize(window));
            Assert.Throws<ActException>(() => _platform.Windows.Maximize(window));
            Assert.Throws<ActException>(() => _platform.Windows.Restore(window));
        }
        Assert.Throws<ActException>(() => _platform.Windows.BringToFront(Other));
        Assert.Empty(_launcher.Started);
        Assert.Empty(_windows.Calls);
        Assert.Empty(Fence.Capabilities.All);
    }

    /// <summary>Dictation goes back to the window it was spoken at. From another program it doesn't: that one would lose the front.</summary>
    [Fact]
    public void It_does_not_take_the_front_from_another_program()
    {
        _windows.ForegroundHandle = Other;
        Assert.Throws<ActException>(() => _platform.Windows.BringToFront(Ours));
        Assert.Empty(_windows.Calls);
        Assert.NotNull(_fence.Broken);
    }

    [Fact]
    public void A_place_in_another_window_is_not_clicked()
    {
        _pointer.There = Other;
        var pointer = _platform.Pointer!;
        Assert.False(pointer.Click(5, 5));
        Assert.False(pointer.Click(5, 5, "right", 1));
        Assert.False(pointer.Wheel(5, 5, 1));
        Assert.False(pointer.CtrlWheel(5, 5, 1));
        Assert.False(pointer.Down(5, 5, "left"));
        Assert.False(pointer.MoveTo(5, 5));
        Assert.Empty(_pointer.Calls);
        // A button that is down comes up in any case.
        Assert.True(pointer.Up(5, 5, "left"));
    }

    [Fact]
    public void A_control_of_another_program_is_only_read()
    {
        _tree.Focused = new FakeUiElement { Name = "Page", ProcessId = 200, CanInvoke = true, CanSelect = true, ToggleState = ToggleValue.Off };
        var control = _platform.Tree.FocusedElement()!;
        Assert.Equal("Page", control.Name);
        Assert.Throws<ActException>(control.Toggle);
        Assert.Throws<ActException>(() => control.Invoke(TimeSpan.Zero));
        Assert.Throws<ActException>(control.Select);
        Assert.Throws<ActException>(control.SetFocus);
        Assert.Throws<ActException>(() => control.TrySetValue("x"));
        Assert.Throws<ActException>(() => control.TryScrollIntoView());
        Assert.Throws<ActException>(control.CloseWindow);
        Assert.False(control.TryClick());
        Assert.Empty(((FakeUiElement)_tree.Focused).Calls);
        Assert.Null(_fence.Broken);
    }

    [Fact]
    public void A_control_of_the_window_works_and_is_still_the_same_one()
    {
        var bold = new FakeUiElement { Name = "Bold", ProcessId = 100, CanInvoke = true };
        _tree.Windows[Ours] = new FakeUiElement { ProcessId = 100, ControlType = "Window" };
        _tree.Descendants.Add(bold);
        var root = _platform.Tree.FromHandle(Ours)!;
        var found = _platform.Tree.FindFirst(root, new ElementQuery(null, "Bold", null))!;
        Assert.True(found.SameAs(_platform.Tree.FindFirst(root, new ElementQuery(null, "Bold", null))!));
        found.Invoke(TimeSpan.Zero);
        Assert.Equal(["Invoke"], bold.Calls);
        Assert.Throws<ActException>(root.CloseWindow);
    }

    /// <summary>What the user had on the clipboard is not taken when nothing can be pasted, and always comes back.</summary>
    [Fact]
    public void The_clipboard_is_left_alone_outside()
    {
        var real = new FakeClip();
        var clipboard = _fence.Around(real);
        Assert.False(clipboard.SetText("kept for the user", passing: false));
        Assert.True(clipboard.SetText("words", passing: true));
        _windows.ForegroundHandle = Other;
        Assert.Null(clipboard.Save());
        Assert.False(clipboard.SetText("words", passing: true));
        Assert.True(clipboard.Restore("before", 1));
        Assert.Equal(["words", "before"], real.Held);
    }

    [Fact]
    public void Somebody_at_the_pc_ends_it()
    {
        _fence.Break("somebody uses the mouse");
        _fence.Break("again");
        Assert.Throws<ActException>(() => _platform.Input.Press(Key.Enter));
        Assert.Equal(["somebody uses the mouse"], _broke);
    }

    private sealed class FakePointer : IPointer
    {
        public nint There { get; set; } = Ours;
        public List<string> Calls { get; } = [];
        public nint WindowAt(int x, int y) => There;
        public bool Click(int x, int y) => Did($"Click {x},{y}");
        public bool Click(int x, int y, string button, int clicks) => Did($"{button} {x},{y}");
        public bool Wheel(int x, int y, int notches) => Did("Wheel");
        public bool CtrlWheel(int x, int y, int notches) => Did("CtrlWheel");
        public bool Down(int x, int y, string button) => Did("Down");
        public bool MoveTo(int x, int y) => Did("MoveTo");
        public bool Up(int x, int y, string button) => true;
        public IReadOnlyList<int>? WindowRect(nint window) => null;

        private bool Did(string what)
        {
            Calls.Add(what);
            return true;
        }
    }

    private sealed class FakeClip : IClipboard
    {
        public List<string> Held { get; } = [];
        public uint Sequence => (uint)Held.Count;
        public object? Save() => "before";

        public bool SetText(string text, bool passing)
        {
            Held.Add(text);
            return true;
        }

        public bool Restore(object saved, uint onlyIf)
        {
            Held.Add((string)saved);
            return true;
        }
    }
}
