using System.Runtime.Versioning;
using VoicePc.Activation;
using VoicePc.Activation.Input;

namespace VoicePc.Platform.Windows.Input;

/// <summary>
/// Layer 2 push-to-talk on Windows: the low-level hook feeds <see cref="PushToTalkKey"/>, which drives
/// the <see cref="ActivationController"/>. A double tap toggles hands-free listening; typing while the
/// key is held ends the press and drops what it captured; a watchdog releases a key whose key-up
/// never arrived. With a Shift talk key, the Sticky Keys and Filter Keys shortcuts are paused while
/// this runs (<see cref="ShiftShortcutGuard"/>).
/// </summary>
/// <remarks>
/// The Copilot key works only for packaged, signed apps, so using it as the talk key waits for MSIX
/// packaging (week 2).
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class TalkKeyHook : IDisposable
{
    private readonly PushToTalkKey key;
    private readonly ActivationController activation;
    private readonly ShiftShortcutGuard shortcuts;
    private readonly LowLevelKeyboardHook hook;
    private readonly Timer watchdog;

    /// <param name="shortcut">A global shortcut watched by the same hook (<see cref="ShortcutPressed"/>); null: none.</param>
    public TalkKeyHook(ActivationController activation, PushToTalkOptions? options = null, KeyShortcut? shortcut = null)
    {
        this.activation = activation;
        key = new PushToTalkKey(options);
        key.Pressed += OnPressed;
        key.Released += OnReleased;
        key.Interrupted += OnInterrupted;
        key.DoubleTapped += OnDoubleTapped;
        key.DiscardAsked += time => DiscardAsked?.Invoke(time);
        key.KeyUpLost += time => KeyUpLost?.Invoke(time);
        // Before the hook starts, so not even the first presses can set off Sticky Keys or Filter Keys.
        shortcuts = new ShiftShortcutGuard(key.Options.VirtualKey);
        try
        {
            hook = new LowLevelKeyboardHook(e =>
            {
                if (shortcut is not null)
                {
                    var (mine, fired) = shortcut.OnKey(e);
                    if (fired)
                    {
                        ShortcutPressed?.Invoke();
                    }
                    if (mine)
                    {
                        return true;
                    }
                }
                bool swallow = key.OnKey(e);
                if (!e.IsUp && !e.Injected)
                {
                    if (e.VirtualKey is not (0x00 or 0xFF)) // some keyboards send these by themselves
                    {
                        PhysicalKeyDown?.Invoke(e);
                    }
                    if (e.VirtualKey != key.Options.VirtualKey)
                    {
                        UserKeyDown?.Invoke(e);
                    }
                }
                return swallow;
            });
        }
        catch
        {
            shortcuts.Dispose();
            throw;
        }
        watchdog = new Timer(_ => key.CheckStuck(MonoClock.Now), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
    }

    /// <summary>
    /// A key other than the talk key went down on a physical keyboard (not SendInput, so neither this
    /// app's typing nor another tool's): the user is typing. Raised on the hook thread; keep it short.
    /// </summary>
    public event Action<KeyEvent>? UserKeyDown;

    /// <summary>Any key went down on a physical keyboard, the talk key too. Raised on the hook thread; keep it short.</summary>
    public event Action<KeyEvent>? PhysicalKeyDown;

    /// <summary>A key during a long press asked to discard it; a second one will. Raised on the hook thread; keep it short.</summary>
    public event Action<TimeSpan>? DiscardAsked;

    /// <summary>The shortcut was pressed. Raised on the hook thread; keep it short.</summary>
    public event Action? ShortcutPressed;

    /// <summary>The watchdog released the talk key because its key-up never arrived (for the console; raised on a timer thread).</summary>
    public event Action<TimeSpan>? KeyUpLost;

    /// <summary>Why a Windows shortcut could not be paused, for the console; null when nothing needs saying.</summary>
    public string? ShortcutWarning => shortcuts.Warning;

    /// <summary>The key's name, for "Hold RightShift to talk".</summary>
    public string KeyName => KeyNames.Describe(key.Options.VirtualKey);

    /// <summary>Windows shortcuts paused while this runs, for the console; null when none.</summary>
    public string? PausedShortcuts => shortcuts.Description;

    public void Dispose()
    {
        watchdog.Dispose();
        hook.Dispose();
        shortcuts.Dispose();
    }

    // These run on the hook thread inside the hook callback: enqueue only.
    private void OnPressed(TimeSpan time, bool shift) => activation.TalkKeyDown(time, shift);

    private void OnReleased(TimeSpan time) => activation.TalkKeyUp(time);

    private void OnInterrupted(TimeSpan time)
    {
        // The user is typing (talk key + a letter), not talking. In hands-free mode keep listening;
        // otherwise drop what this press captured.
        activation.TalkKeyUp(time);
        if (!activation.HandsFree)
        {
            activation.CancelUtterance(time);
        }
    }

    private void OnDoubleTapped(TimeSpan time) => activation.ToggleHandsFree(time);
}
