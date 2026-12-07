using VoicePc.Activation;
using VoicePc.Speech;

namespace VoicePc.Routing;

/// <summary>
/// Layer 4's mode state (architecture doc, "Layer 4 · Mode manager and router"): Command, Dictation,
/// Spelling and Sleep, whether the mode follows focus, and what Spelling and Sleep return to. Every
/// change is pushed to Layer 2's <see cref="ActivationController"/>, which picks the endpoint pause
/// from the mode (300 ms command, 800 ms dictation), and announced as <see cref="RoutingModeChanged"/>.
/// Not thread-safe: the router's thread owns it.
/// </summary>
public sealed class ModeManager
{
    private readonly ActivationController? activation;
    private readonly bool spelling;
    private readonly List<SpeechEvent> pending = [];

    /// <param name="spelling">Spelling mode is shelved: unless true, nothing enters it (a Spelling start mode becomes Command).</param>
    public ModeManager(ActivationController? activation, RecognitionMode startMode = RecognitionMode.Command, bool followFocus = true, bool spelling = false)
    {
        this.activation = activation;
        this.spelling = spelling;
        if (startMode == RecognitionMode.Spelling && !spelling)
        {
            startMode = RecognitionMode.Command;
        }
        Mode = startMode;
        BaseMode = startMode is RecognitionMode.Command or RecognitionMode.Dictation ? startMode : RecognitionMode.Command;
        Policy = followFocus ? ModePolicy.Auto : ModePolicy.Manual;
    }

    public RecognitionMode Mode { get; private set; }

    /// <summary>Command or Dictation: where Spelling and Sleep return to.</summary>
    public RecognitionMode BaseMode { get; private set; }

    public ModePolicy Policy { get; private set; }

    /// <summary>The last focus reported, if any.</summary>
    public FocusInfo? Focus { get; private set; }

    /// <summary>Pushes the start-up mode to Layer 2 and announces it.</summary>
    public IReadOnlyList<SpeechEvent> Initialize(TimeSpan time)
    {
        activation?.SetMode(Mode, time);
        pending.Add(new RoutingModeChanged(time, Mode, Policy, BaseMode, "start"));
        return Drain();
    }

    /// <summary>Carries out a control action; returns the events it produced.</summary>
    public IReadOnlyList<SpeechEvent> Apply(ControlAction action, TimeSpan time)
    {
        switch (action)
        {
            case ControlAction.StartListening:
                activation?.SetHandsFree(true, time);
                if (Mode == RecognitionMode.Sleep)
                {
                    SetMode(BaseFromFocus(), time, "start listening");
                }
                break;
            case ControlAction.StopListening:
                activation?.SetHandsFree(false, time);
                break;
            case ControlAction.Sleep:
                if (Mode != RecognitionMode.Sleep)
                {
                    SetMode(RecognitionMode.Sleep, time, "go to sleep");
                }
                break;
            case ControlAction.Wake:
                SetMode(BaseFromFocus(), time, "wake up");
                break;
            case ControlAction.CommandMode:
                Policy = ModePolicy.Manual;
                BaseMode = RecognitionMode.Command;
                SetMode(RecognitionMode.Command, time, "command mode", force: true);
                break;
            case ControlAction.DictationMode:
                Policy = ModePolicy.Manual;
                BaseMode = RecognitionMode.Dictation;
                SetMode(RecognitionMode.Dictation, time, "dictation mode", force: true);
                break;
            case ControlAction.SpellingMode when !spelling:
                break; // shelved
            case ControlAction.SpellingMode:
                if (Mode is RecognitionMode.Command or RecognitionMode.Dictation)
                {
                    BaseMode = Mode;
                }
                SetMode(RecognitionMode.Spelling, time, "spelling");
                break;
            case ControlAction.AutoMode:
                Policy = ModePolicy.Auto;
                BaseMode = BaseFromFocus();
                SetMode(BaseMode, time, "default mode", force: true);
                break;
            case ControlAction.Stop:
                break;
        }
        return Drain();
    }

    /// <summary>Leaves Spelling (after "done" or "cancel").</summary>
    public IReadOnlyList<SpeechEvent> EndSpelling(TimeSpan time, string reason)
    {
        if (Mode == RecognitionMode.Spelling)
        {
            SetMode(BaseFromFocus(), time, reason);
        }
        return Drain();
    }

    /// <summary>Focus moved: in Auto policy a text field means Dictation, anything else Command.</summary>
    public IReadOnlyList<SpeechEvent> OnFocus(FocusInfo focus, TimeSpan time)
    {
        Focus = focus;
        if (Policy == ModePolicy.Auto)
        {
            var target = focus.IsTextInput ? RecognitionMode.Dictation : RecognitionMode.Command;
            if (BaseMode != target)
            {
                BaseMode = target;
                if (Mode is RecognitionMode.Command or RecognitionMode.Dictation)
                {
                    SetMode(target, time, focus.IsTextInput ? "focus in a text field" : "focus outside text fields");
                }
                else
                {
                    pending.Add(new RoutingModeChanged(time, Mode, Policy, BaseMode, "focus moved"));
                }
            }
        }
        return Drain();
    }

    private RecognitionMode BaseFromFocus() =>
        Policy == ModePolicy.Auto && Focus is { } f ? (f.IsTextInput ? RecognitionMode.Dictation : RecognitionMode.Command) : BaseMode;

    private void SetMode(RecognitionMode mode, TimeSpan time, string reason, bool force = false)
    {
        if (mode == Mode && !force)
        {
            return;
        }
        Mode = mode;
        if (mode is RecognitionMode.Command or RecognitionMode.Dictation)
        {
            BaseMode = mode;
        }
        activation?.SetMode(mode, time);
        pending.Add(new RoutingModeChanged(time, Mode, Policy, BaseMode, reason));
    }

    private IReadOnlyList<SpeechEvent> Drain()
    {
        if (pending.Count == 0)
        {
            return [];
        }
        var copy = pending.ToArray();
        pending.Clear();
        return copy;
    }
}
