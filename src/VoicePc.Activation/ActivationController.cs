using System.Collections.Concurrent;

namespace VoicePc.Activation;

/// <summary>A timestamped request to change the gate. Applied by the pipeline when the audio reaches <see cref="Time"/>.</summary>
public abstract record ActivationInput(TimeSpan Time);

public sealed record TalkKeyDown(TimeSpan Time, bool Shift) : ActivationInput(Time);

public sealed record TalkKeyUp(TimeSpan Time) : ActivationInput(Time);

public sealed record HandsFreeChanged(TimeSpan Time, bool On) : ActivationInput(Time);

public sealed record PlaybackChanged(TimeSpan Time, bool Playing) : ActivationInput(Time);

public sealed record ModeChanged(TimeSpan Time, RecognitionMode Mode) : ActivationInput(Time);

public sealed record CancelRequested(TimeSpan Time) : ActivationInput(Time);

public sealed record CommandCompleted(TimeSpan Time, long UtteranceId) : ActivationInput(Time);

public sealed record CommandNotFinished(TimeSpan Time, long UtteranceId) : ActivationInput(Time);

/// <summary>
/// Layer 2's control surface, callable from any thread: the talk-key hook, Layer 4 (for "start
/// listening", "stop listening", mode switches and "stop"), and the speech output (half-duplex mute).
/// Requests are timestamped and queued; the pipeline applies each one when it processes the audio
/// captured at that moment, so a key press lines up with the exact sample it happened at even though
/// audio arrives tens of milliseconds later.
/// </summary>
public sealed class ActivationController
{
    private readonly ConcurrentQueue<ActivationInput> queue = new();
    private readonly object gate = new();
    private int playbackDepth;

    /// <summary>
    /// Raised on the caller's thread when the requested state changes, for UI. It can run inside the
    /// keyboard hook, so handlers must only post work elsewhere.
    /// </summary>
    public event Action? Changed;

    /// <summary>The talk key is down (as requested; the pipeline may not have reached it yet).</summary>
    public bool TalkKeyHeld { get; private set; }

    /// <summary>Hands-free listening is on.</summary>
    public bool HandsFree { get; private set; }

    /// <summary>The assistant is speaking or playing audio, so listening is paused.</summary>
    public bool Muted => Volatile.Read(ref playbackDepth) > 0;

    public RecognitionMode Mode { get; private set; } = RecognitionMode.Command;

    public void TalkKeyDown(TimeSpan time, bool shift)
    {
        lock (gate)
        {
            TalkKeyHeld = true;
        }
        Enqueue(new TalkKeyDown(time, shift));
    }

    public void TalkKeyUp(TimeSpan time)
    {
        lock (gate)
        {
            TalkKeyHeld = false;
        }
        Enqueue(new TalkKeyUp(time));
    }

    /// <summary>"start listening" / "stop listening" (and "wake up" after a mode change to Sleep, if Layer 4 wants it).</summary>
    public void SetHandsFree(bool on, TimeSpan? time = null)
    {
        lock (gate)
        {
            HandsFree = on;
        }
        Enqueue(new HandsFreeChanged(time ?? MonoClock.Now, on));
    }

    public void ToggleHandsFree(TimeSpan? time = null)
    {
        bool on;
        lock (gate)
        {
            on = !HandsFree;
        }
        SetHandsFree(on, time);
    }

    /// <summary>
    /// Half-duplex echo guard (architecture doc, Layer 1 "Echo"): call before the assistant speaks or
    /// plays a sound and <see cref="EndPlayback"/> afterwards. Calls nest.
    /// </summary>
    public void BeginPlayback(TimeSpan? time = null)
    {
        if (Interlocked.Increment(ref playbackDepth) == 1)
        {
            Enqueue(new PlaybackChanged(time ?? MonoClock.Now, true));
        }
    }

    public void EndPlayback(TimeSpan? time = null)
    {
        int depth = Interlocked.Decrement(ref playbackDepth);
        if (depth < 0)
        {
            Interlocked.Exchange(ref playbackDepth, 0);
            return;
        }
        if (depth == 0)
        {
            Enqueue(new PlaybackChanged(time ?? MonoClock.Now, false));
        }
    }

    /// <summary>Layer 4's current mode; picks the endpoint pause (300 ms command, 800 ms dictation by default).</summary>
    public void SetMode(RecognitionMode mode, TimeSpan? time = null)
    {
        lock (gate)
        {
            Mode = mode;
        }
        Enqueue(new ModeChanged(time ?? MonoClock.Now, mode));
    }

    /// <summary>Abandons the utterance in progress ("stop", Esc); it is emitted with <see cref="Speech.SegmentEndReason.Cancelled"/>.</summary>
    public void CancelUtterance(TimeSpan? time = null) => Enqueue(new CancelRequested(time ?? MonoClock.Now));

    /// <summary>
    /// 28 Dec 2026: what was heard of that utterance so far is a whole command on its own ("stop"), so the
    /// ordinary command pause ends it although the talk key is still held. No effect once the user speaks
    /// again, or on another utterance.
    /// </summary>
    public void CommandComplete(long utteranceId, TimeSpan? time = null) => queue.Enqueue(new CommandCompleted(time ?? MonoClock.Now, utteranceId));

    /// <summary>
    /// 28 Dec 2026: what was heard of that utterance so far cannot be all of it ("open a new tab and"), so it waits for
    /// <see cref="Endpointing.EndpointerOptions.UnfinishedCommandPause"/>. No effect once the user speaks again, or on another utterance.
    /// </summary>
    public void CommandUnfinished(long utteranceId, TimeSpan? time = null) => queue.Enqueue(new CommandNotFinished(time ?? MonoClock.Now, utteranceId));

    /// <summary>Moves queued requests into <paramref name="into"/> (pipeline thread).</summary>
    internal void Drain(List<ActivationInput> into)
    {
        while (queue.TryDequeue(out var input))
        {
            into.Add(input);
        }
    }

    private void Enqueue(ActivationInput input)
    {
        queue.Enqueue(input);
        Changed?.Invoke();
    }
}
