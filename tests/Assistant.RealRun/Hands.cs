using System.Runtime.InteropServices;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;

namespace Assistant.RealRun;

/// <summary>
/// The person of the test: moves the mouse, clicks on the bar and its cards, and types a word into the box on a card. The same fence as for the app: only in
/// the test window and in the windows of the app itself, and never when another program is in front.
/// </summary>
internal sealed class Hands(TheWindow window) : IDisposable
{
    private readonly WindowsPlatform _windows = new();

    private IWindowManager Windows => _windows.Platform.Windows;

    private bool IsOurs(nint there) => there != 0 && Windows.ProcessIdOf(there) is var process && (process == Environment.ProcessId || process == Windows.ProcessIdOf(window.Handle));

    /// <summary>Another program is in front, or the screen is locked.</summary>
    public string? WhyNot() => Windows.Foreground() is var front && IsOurs(front) ? null : front == 0 ? "no window is in front" : $"{Windows.ProcessName(Windows.ProcessIdOf(front))} is in front";

    /// <summary>The one time that a window is brought to the front: ours, at the beginning. No key is pressed for it.</summary>
    public bool BringTestWindow() => Bring(window.Handle);

    public bool Bring(nint ours)
    {
        for (var i = 0; i < 20 && Windows.Foreground() != ours; i++)
        {
            // Windows lets the program change the window in front that has sent the last input: a move of nothing.
            var nothing = new Input { Type = 0, Flags = 1 };
            SendInput(1, [nothing], Marshal.SizeOf<Input>());
            SetForegroundWindow(ours);
            Thread.Sleep(100);
        }
        return Windows.Foreground() == ours;
    }

    public void MoveTo(int x, int y)
    {
        Check(x, y);
        SetCursorPos(x, y);
    }

    public void Click(int x, int y)
    {
        Check(x, y);
        _windows.Platform.Pointer!.Click(x, y);
    }

    /// <summary>Into a box of the app's own card, which has the keyboard then.</summary>
    public void TypeIntoCard(string text)
    {
        if (Windows.ProcessIdOf(Windows.Foreground()) != Environment.ProcessId) throw new InvalidOperationException("The card does not have the keyboard.");
        _windows.Platform.Input.Type(text, CancellationToken.None);
    }

    /// <summary>The user types or presses keys in the test window, and nowhere else.</summary>
    public void Type(string text)
    {
        InTestWindow();
        _windows.Platform.Input.Type(text, CancellationToken.None);
    }

    /// <summary>As the app typed until 27 Dec 2026: a pause after each letter, and no look whether it was taken.</summary>
    public void TypeBlind(string text)
    {
        foreach (var letter in text)
        {
            InTestWindow();
            var keys = new[] { new KeyInput { Type = 1, Scan = letter, Flags = 4 }, new KeyInput { Type = 1, Scan = letter, Flags = 4 | 2 } };
            SendInput(2, keys, Marshal.SizeOf<KeyInput>());
            Thread.Sleep(25);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KeyInput
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, KeyInput[] inputs, int size);

    public void Press(int times, params Key[] keys)
    {
        InTestWindow();
        for (var i = 0; i < times; i++) _windows.Platform.Input.Press(keys);
    }

    private void InTestWindow()
    {
        if (Windows.ProcessIdOf(Windows.Foreground()) != Windows.ProcessIdOf(window.Handle)) throw new InvalidOperationException("The test window does not have the keyboard.");
    }

    public void EnterInCard()
    {
        if (Windows.ProcessIdOf(Windows.Foreground()) != Environment.ProcessId) throw new InvalidOperationException("The card does not have the keyboard.");
        _windows.Platform.Input.Press(Key.Enter);
    }

    private void Check(int x, int y)
    {
        if (WhyNot() is { } why) throw new InvalidOperationException($"Not clicked: {why}.");
        if (!IsOurs(_windows.Platform.Pointer!.WindowAt(x, y))) throw new InvalidOperationException($"Not clicked: at {x}, {y} is another program.");
    }

    public void Dispose() => _windows.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public int Type, Pad, X, Y, Data, Flags, Time, Pad2;
        public nint Extra;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
}
