using Assistant.Speech.VoicePc;

namespace Assistant.Voice;

/// <summary>
/// Vision lane, Step 5: the smile's "listen for one utterance". Hands-free on until the next utterance ends (or
/// none starts within gesture.face.listen_wait_ms), then off again; only when hands-free was off and the talk key
/// is up. It uses the speech source's public switch and events: Blocks 1-4 are unchanged.
/// </summary>
public sealed class ListenOnce : IDisposable
{
    private readonly VoicePcSpeechSource _speech;
    private readonly TimeSpan _wait;
    private readonly Lock _gate = new();
    private Timer? _timer;
    private int _state; // 0 idle, 1 waiting for speech, 2 hearing it

    public ListenOnce(VoicePcSpeechSource speech, TimeSpan wait)
    {
        _speech = speech;
        _wait = wait;
        speech.OnSpeechStarted += Heard;
        speech.OnSpeechEnded += Ended;
        speech.OnNoSpeech += NoSpeech;
    }

    /// <summary>Hands-free is on for this one utterance only: the user has not turned it on.</summary>
    public bool IsOpen => Volatile.Read(ref _state) != 0;

    /// <summary><see cref="IsOpen"/> is another one. Raised on any thread, which must not be made to wait.</summary>
    public event Action<bool>? Changed;

    /// <summary>Opens the microphone for one utterance; false when it was open already (hands-free or the talk key).</summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_state != 0 || _speech.Activation.HandsFree || _speech.Activation.TalkKeyHeld) return false;
            _state = 1;
            _speech.SetHandsFree(true);
            _timer?.Dispose();
            _timer = new Timer(_ => TimedOut(), null, _wait, Timeout.InfiniteTimeSpan);
        }
        Changed?.Invoke(true);
        return true;
    }

    private void Heard(SpeechStart _)
    {
        lock (_gate)
        {
            if (_state != 1) return;
            _state = 2;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Ended(SpeechEnd _) => Close(2);

    private void NoSpeech(Contracts.SpeechNoSpeech _) => Close(2);

    private void TimedOut() => Close(1);

    private void Close(int from)
    {
        lock (_gate)
        {
            if (_state != from) return;
            _state = 0;
            _timer?.Dispose();
            _timer = null;
            if (_speech.Activation.HandsFree) _speech.SetHandsFree(false);
        }
        Changed?.Invoke(false);
    }

    public void Dispose()
    {
        _speech.OnSpeechStarted -= Heard;
        _speech.OnSpeechEnded -= Ended;
        _speech.OnNoSpeech -= NoSpeech;
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
