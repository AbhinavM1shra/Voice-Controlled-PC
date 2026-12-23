namespace VoicePc.Activation.Input;

/// <summary>One keyboard event as a low-level hook sees it.</summary>
/// <param name="VirtualKey">Windows virtual-key code (left/right modifiers are distinct in low-level hooks).</param>
/// <param name="IsUp">Key release (otherwise a press or auto-repeat).</param>
/// <param name="Injected">Synthesised with SendInput rather than typed.</param>
/// <param name="ExtraInfo">The event's dwExtraInfo; <see cref="InputMarker.Value"/> marks this app's own input.</param>
/// <param name="Time">When the hook saw it, on the <see cref="MonoClock"/> timeline.</param>
public readonly record struct KeyEvent(int VirtualKey, bool IsUp, bool Injected, nuint ExtraInfo, TimeSpan Time);

/// <summary>Settings for <see cref="PushToTalkKey"/>.</summary>
public sealed record PushToTalkOptions
{
    /// <summary>
    /// The talk key. Right Shift by default: one key that every keyboard has, including laptops whose
    /// Copilot key replaced Right Ctrl, and not a screen-reader modifier (NVDA/JAWS use CapsLock or
    /// Insert). It is swallowed, so capitals come from Left Shift; with a Shift talk key the Shift
    /// escape is the other Shift. See <see cref="KeyNames"/> for other names.
    /// </summary>
    public int VirtualKey { get; init; } = KeyNames.RightShift;

    /// <summary>
    /// Swallow the talk key so the focused app never sees it. Keeps a held modifier from combining
    /// with keys the assistant types (Layer 7), and stops CapsLock from toggling.
    /// </summary>
    public bool Suppress { get; init; } = true;

    /// <summary>Accept the talk key from other apps' injected input (on-screen keyboards, switch access). Our own injections are always ignored.</summary>
    public bool AcceptInjected { get; init; } = true;

    /// <summary>A quick double tap toggles hands-free listening (Wispr Flow uses the same gesture to start hands-free dictation).</summary>
    public bool DoubleTapTogglesHandsFree { get; init; } = true;

    /// <summary>Longest press that counts as a tap.</summary>
    public TimeSpan TapMaxDuration { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Most time between the two taps.</summary>
    public TimeSpan DoubleTapWindow { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Safety release: if no key-up arrives (Windows can drop a low-level hook that times out, and the
    /// hook sees nothing on the secure desktop), the talk key is treated as released after this long.
    /// </summary>
    public TimeSpan MaxHold { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Lost key-up detection. Windows repeats a held key's key-down, Shift included, every 33–400 ms
    /// once the 0.25–1 s repeat delay has passed. When repeats were seen during a press and then stop
    /// for this long, the key is up and its key-up never reached the hook (on 6 Dec a Windows
    /// accessibility prompt took one and left the microphone open for 82 s). Zero turns the check off;
    /// a press without repeats (Filter Keys' repeat turned off, some remote sessions), or one where
    /// another key went down and took over the repeating, falls back to <see cref="MaxHold"/>.
    /// </summary>
    public TimeSpan RepeatSilence { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// 20 Dec 2026: once a press has lasted this long, another key no longer throws away what was said at
    /// once: the first one asks (<see cref="PushToTalkKey.DiscardAsked"/>), a second within
    /// <see cref="ConfirmDiscardWithin"/> discards. Null: the first key always discards.
    /// </summary>
    public TimeSpan? ConfirmDiscardAfter { get; init; }

    public TimeSpan ConfirmDiscardWithin { get; init; } = TimeSpan.FromSeconds(3);
}

/// <summary>
/// Talk-key logic, independent of how key events are captured (the Windows hook feeds it), so the
/// rules are unit-tested: press/release, auto-repeat, suppression, injected input, the Shift escape,
/// typing interruptions, double tap and the stuck-key watchdog.
/// </summary>
/// <remarks>
/// A physical key other than a modifier going down while the talk key is held means the user is
/// typing (Right Shift + a letter), not talking: the press ends there (<see cref="Interrupted"/>) and
/// never counts as a tap, so typing capitals out of habit cannot toggle hands-free listening. Modifiers
/// do not interrupt (OBS users report Shift cutting their push-to-talk as a bug). Injected keys are
/// never the user typing: this app's own carry <see cref="InputMarker.Value"/> and are ignored
/// outright, and any other injected key (another assistive tool, or an injection of ours that missed
/// the marker) passes through without ending the press or splitting a double tap. Otherwise the
/// assistant still typing the previous sentence would cancel the user's next press.
/// </remarks>
public sealed class PushToTalkKey
{
    private readonly PushToTalkOptions options;
    private readonly object gate = new();
    private bool held;      // the talk key is physically down
    private bool talking;   // ... and the press still counts (no other key interrupted it)
    private bool leftShift;
    private bool rightShift;
    private TimeSpan downTime;
    private TimeSpan lastDownSeen; // the press or its latest auto-repeat
    private bool sawRepeat;        // auto-repeat seen for this press (and no other key since)
    private TimeSpan? lastTapEnd;
    private TimeSpan? discardAsked; // a key asked to discard this long press
    private int otherKeyDown;       // the last other key that went down and has not come up: its auto-repeat is not a second press

    public PushToTalkKey(PushToTalkOptions? options = null)
    {
        this.options = options ?? new PushToTalkOptions();
    }

    /// <summary>Talk key went down; the flag says whether Shift was held (Layer 4: force typing).</summary>
    public event Action<TimeSpan, bool>? Pressed;

    /// <summary>Talk key went up (not raised for a press that was <see cref="Interrupted"/>).</summary>
    public event Action<TimeSpan>? Released;

    /// <summary>The user typed during the press (a physical key other than a modifier): the press is over and what it captured should be dropped.</summary>
    public event Action<TimeSpan>? Interrupted;

    /// <summary>Another key during a long press: nothing is discarded unless one comes again (<see cref="PushToTalkOptions.ConfirmDiscardAfter"/>).</summary>
    public event Action<TimeSpan>? DiscardAsked;

    public event Action<TimeSpan>? DoubleTapped;

    /// <summary>The watchdog released a talk key whose key-up never arrived (raised before <see cref="Released"/>).</summary>
    public event Action<TimeSpan>? KeyUpLost;

    public PushToTalkOptions Options => options;

    public bool IsHeld
    {
        get
        {
            lock (gate)
            {
                return held;
            }
        }
    }

    /// <summary>Feeds one key event. Returns true when the event should be swallowed. Must be fast: it runs inside the hook.</summary>
    public bool OnKey(in KeyEvent e)
    {
        if (e.ExtraInfo == InputMarker.Value)
        {
            return false; // this app's own synthesised input never counts
        }
        if (e.Injected && !options.AcceptInjected)
        {
            return false;
        }

        Action? raise = null;
        bool swallow = false;
        TimeSpan time = e.Time; // 'in' parameters cannot be captured by lambdas
        lock (gate)
        {
            if (e.VirtualKey == options.VirtualKey)
            {
                swallow = options.Suppress;
                if (!e.IsUp)
                {
                    if (!held)
                    {
                        held = true;
                        talking = true;
                        downTime = time;
                        lastDownSeen = time;
                        sawRepeat = false;
                        discardAsked = null;
                        otherKeyDown = 0;
                        bool shift = leftShift || rightShift; // the talk key itself never counts as Shift
                        raise = () => Pressed?.Invoke(time, shift);
                    }
                    else
                    {
                        // Auto-repeat: nothing to raise, but it proves the key is still down.
                        lastDownSeen = time;
                        sawRepeat = true;
                    }
                }
                else if (held)
                {
                    held = false;
                    if (talking)
                    {
                        talking = false;
                        raise = () => Released?.Invoke(time);
                        raise += TapEnded(time);
                    }
                    else
                    {
                        lastTapEnd = null; // an interrupted press is never a tap
                    }
                }
            }
            else
            {
                TrackShift(e);
                bool repeated = !e.IsUp && otherKeyDown == e.VirtualKey;
                if (e.IsUp && otherKeyDown == e.VirtualKey)
                {
                    otherKeyDown = 0;
                }
                if (!e.IsUp && held)
                {
                    sawRepeat = false; // the new key takes over the repeating; only MaxHold applies now
                }
                // Only a physical key is the user typing. An injected one (another tool's, or ours sent
                // without InputMarker.Value) neither ends the press nor splits a double tap.
                if (!e.IsUp && !e.Injected && !KeyNames.IsModifier(e.VirtualKey) && e.VirtualKey is not (0x00 or 0xFF))
                {
                    lastTapEnd = null; // keys between two taps make them two separate taps
                    otherKeyDown = e.VirtualKey;
                    if (talking && options.ConfirmDiscardAfter is { } confirmAfter && time - downTime > confirmAfter
                        && (repeated || discardAsked is not { } asked || time - asked > options.ConfirmDiscardWithin))
                    {
                        if (!repeated)
                        {
                            discardAsked = time;
                            raise = () => DiscardAsked?.Invoke(time);
                        }
                    }
                    else if (talking)
                    {
                        talking = false;
                        raise = () => Interrupted?.Invoke(time);
                    }
                }
            }
        }
        raise?.Invoke();
        return swallow;
    }

    /// <summary>
    /// Releases a talk key whose key-up was lost: its auto-repeat stopped for
    /// <see cref="PushToTalkOptions.RepeatSilence"/>, or it has been "held" longer than
    /// <see cref="PushToTalkOptions.MaxHold"/>. Call about every half second.
    /// </summary>
    public bool CheckStuck(TimeSpan now)
    {
        bool wasTalking;
        TimeSpan releasedAt;
        lock (gate)
        {
            if (!held)
            {
                return false;
            }
            bool repeatsStopped = options.RepeatSilence > TimeSpan.Zero && sawRepeat && now - lastDownSeen >= options.RepeatSilence;
            if (!repeatsStopped && now - downTime < options.MaxHold)
            {
                return false;
            }
            held = false;
            wasTalking = talking;
            talking = false;
            lastTapEnd = null;
            // The key went up shortly after its last repeat; end the press there, not seconds later.
            releasedAt = repeatsStopped ? lastDownSeen : now;
        }
        KeyUpLost?.Invoke(releasedAt);
        if (wasTalking)
        {
            Released?.Invoke(releasedAt);
        }
        return true;
    }

    /// <summary>Double-tap bookkeeping for a press that just ended normally (called under the lock).</summary>
    private Action? TapEnded(TimeSpan time)
    {
        if (!options.DoubleTapTogglesHandsFree || time - downTime > options.TapMaxDuration)
        {
            lastTapEnd = null;
            return null;
        }
        if (lastTapEnd is { } previous && downTime - previous <= options.DoubleTapWindow)
        {
            lastTapEnd = null;
            return () => DoubleTapped?.Invoke(time);
        }
        lastTapEnd = time;
        return null;
    }

    private void TrackShift(in KeyEvent e)
    {
        switch (e.VirtualKey)
        {
            case KeyNames.LeftShift or 0x10:
                leftShift = !e.IsUp;
                break;
            case KeyNames.RightShift:
                rightShift = !e.IsUp;
                break;
        }
    }
}
