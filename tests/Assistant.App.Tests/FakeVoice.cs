using Assistant.App.Engine;

namespace Assistant.App.Tests;

/// <summary>A voice control that is what a test says it is, and remembers what was asked of it.</summary>
internal sealed class FakeVoice(VoiceState state = VoiceState.Starting) : IVoice
{
    private VoiceNow _now = new(state, "Right Shift");

    public VoiceNow Now
    {
        get => _now;
        set
        {
            _now = value;
            Changed?.Invoke();
        }
    }

    public event Action? Changed;

    public List<string> Asked { get; } = [];

    public void TryAgain() => Asked.Add("try again");
}
