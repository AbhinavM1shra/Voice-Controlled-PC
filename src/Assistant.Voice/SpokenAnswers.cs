using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace Assistant.Voice;

/// <summary>
/// Talk and act, step 7 (21 Dec 2026, optional): answers read aloud with the Windows voice on this PC
/// (Windows.Media.SpeechSynthesis, nothing leaves the PC). Off unless chat.speak is true or --speak is given.
/// While it speaks, and for <see cref="EchoMs"/> after, what the microphone hears is not acted on (the
/// assistant must not take its own voice for a command); "stop" said then ends the speech instead.
/// A new answer replaces one still being read.
/// </summary>
public sealed class SpokenAnswers : IDisposable
{
    /// <summary>The room's echo after the voice ends.</summary>
    public const int EchoMs = 400;

    private readonly Lock _gate = new();
    private readonly SpeechSynthesizer _voice = new();
    private readonly MediaPlayer _player = new() { AutoPlay = false };
    private SpeechSynthesisStream? _stream;
    private bool _speaking;
    private DateTimeOffset _endedAt = DateTimeOffset.MinValue;

    public SpokenAnswers()
    {
        _player.MediaEnded += (_, _) => Ended();
        _player.MediaFailed += (_, _) => Ended();
    }

    /// <summary>Speaking now, or stopped less than <see cref="EchoMs"/> ago.</summary>
    public bool IsSpeaking
    {
        get
        {
            lock (_gate) return _speaking || (DateTimeOffset.Now - _endedAt).TotalMilliseconds < EchoMs;
        }
    }

    /// <summary>Starts reading the answer; never throws (no voice installed: nothing is said).</summary>
    public async Task SpeakAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var stream = await _voice.SynthesizeTextToStreamAsync(text);
            lock (_gate)
            {
                _player.Pause();
                _stream?.Dispose();
                _stream = stream;
                _player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
                _speaking = true;
            }
            _player.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Ended();
        }
    }

    /// <summary>Stops reading at once.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_speaking) return;
            _player.Pause();
        }
        Ended();
    }

    private void Ended()
    {
        lock (_gate)
        {
            _speaking = false;
            _endedAt = DateTimeOffset.Now;
        }
    }

    public void Dispose()
    {
        _player.Dispose();
        _voice.Dispose();
        _stream?.Dispose();
    }
}
