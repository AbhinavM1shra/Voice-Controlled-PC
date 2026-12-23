using VoicePc.Speech;

namespace Assistant.Voice;

/// <summary>What the microphone gave while it was tested.</summary>
public enum MicrophoneTest
{
    /// <summary>Loud enough to be understood.</summary>
    HearsYou,
    /// <summary>There is sound, but no more than the room makes, or so little that words are lost.</summary>
    VeryQuiet,
    /// <summary>Nothing at all: it is muted, or it does not work.</summary>
    NoSound,
}

/// <summary>
/// Judges a microphone by its level alone, about ten numbers a second. The limits come from the recordings: spoken words were
/// at their loudest between -34 and -14 dB, and the room between -57 dB and nothing. A fan can be as loud as a voice, but it
/// stays as loud, and a microphone that has just been opened gets louder for a second or two; a voice comes and goes. His
/// estimate of the room is no help here: it takes a minute after the start.
/// </summary>
internal sealed class LevelTest
{
    /// <summary>dB below the loudest that is possible.</summary>
    private const float Loud = -42, Goes = 10, Nothing = -85;

    /// <summary>How often it has to be loud: once can be a key or the table.</summary>
    private const int Times = 3;

    private float _loudest = Nothing;
    private int _loud;
    private bool _sound, _went;

    public void Take(InputLevel level)
    {
        if (!float.IsFinite(level.RmsDbfs) || level.RmsDbfs <= Nothing) return;
        _sound = true;
        _loudest = Math.Max(_loudest, level.RmsDbfs);
        if (level.RmsDbfs >= Loud) _loud++;
        if (_loudest >= Loud && level.RmsDbfs <= _loudest - Goes) _went = true;
    }

    /// <summary>It is known already, so the user need not wait.</summary>
    public bool HearsYou => _loud >= Times && _went;

    public MicrophoneTest Result => HearsYou ? MicrophoneTest.HearsYou : _sound ? MicrophoneTest.VeryQuiet : MicrophoneTest.NoSound;
}
