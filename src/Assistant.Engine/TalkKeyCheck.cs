using System.Runtime.InteropServices;
using Assistant.Act.Platform;
using VoicePc.Activation;
using VoicePc.Activation.Input;

namespace Assistant.Voice;

/// <summary>
/// Whether the talk key still reaches this program. Windows takes a keyboard hook away without a word when it once answers too
/// late, and nothing shows that but a key: so this taps the talk key and looks whether the tap arrives. The hook keeps it
/// from every other program, as it does when the user presses the key.
/// </summary>
internal static class TalkKeyCheck
{
    /// <param name="talkKey">The option; null: the default key.</param>
    /// <param name="tap">Presses the key and lets it go. The tests put something else here.</param>
    public static async Task<bool> ArrivesAsync(ActivationController activation, string? talkKey, Action<int>? tap = null)
    {
        var key = talkKey is null ? KeyNames.RightShift : KeyNames.Parse(talkKey);
        // The user is holding it. And if a tap of Caps Lock did not arrive here, it would switch the capitals.
        if (activation.TalkKeyHeld || key is KeyNames.CapsLock or ScrollLock) return true;
        var arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Look()
        {
            if (activation.TalkKeyHeld) arrived.TrySetResult(true);
        }
        activation.Changed += Look;
        try
        {
            (tap ?? Tap)(key);
            return await Task.WhenAny(arrived.Task, Task.Delay(1000)).ConfigureAwait(false) == arrived.Task;
        }
        finally
        {
            activation.Changed -= Look;
        }
    }

    /// <summary>
    /// The user is at the desktop. While the PC is locked, or Windows asks for a password, no program gets a key: then a tap says nothing.
    /// </summary>
    public static bool CanTell(IWindowManager windows)
    {
        var desktop = OpenInputDesktop(0, false, SwitchDesktop);
        if (desktop == 0 || !CloseDesktop(desktop)) return false;
        // The same with a window of a program that runs as administrator in front.
        return windows.SelfIsElevated || windows.Foreground() is not (var front and not 0) || !windows.IsElevated(windows.ProcessIdOf(front));
    }

    private static void Tap(int key)
    {
        // The keys at the right have the "extended" sign, except Shift.
        var extended = key is KeyNames.RightCtrl or KeyNames.RightAlt ? Extended : 0;
        var input = new Input[] { new() { Type = Keyboard, Key = (ushort)key, Flags = extended }, new() { Type = Keyboard, Key = (ushort)key, Flags = extended | Up } };
        _ = SendInput(input.Length, input, Marshal.SizeOf<Input>());
    }

    private const int ScrollLock = 0x91;
    private const int Keyboard = 1;
    private const uint Extended = 1, Up = 2;

    // INPUT with its keyboard part. The mouse part, which is larger, gives it its size.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }

    private const uint SwitchDesktop = 0x100;

    [DllImport("user32.dll")]
    private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SendInput(int count, Input[] input, int size);
}
