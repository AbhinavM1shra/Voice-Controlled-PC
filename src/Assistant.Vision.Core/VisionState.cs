using System.Globalization;

namespace Assistant.Vision;

/// <summary>What a vision voice command or the hotkey did: the line Block 11 shows, and whether a setting changed.</summary>
/// <param name="Say">The message for the user (console and Block 11).</param>
/// <param name="Changed">A setting changed (a vision.session change line is written).</param>
/// <param name="Warning">Shown as a warning: nothing was done.</param>
public sealed record VisionReply(string Say, bool Changed, bool Warning = false);

/// <summary>
/// The vision lane's switches (Step 1): camera, gestures, pointer, dwell. Pure: the lane turns the camera on and
/// off and moves the pointer; this only decides and says what each command means. Not thread-safe: one caller.
/// </summary>
public sealed class VisionState(GestureFlag flag, GestureConfig config)
{
    /// <summary>The camera runs (it starts on with --gesture, --gesture=all and --gesture=hands; never with --gesture=mouse).</summary>
    public bool CameraOn { get; private set; } = flag.Camera;

    /// <summary>Face and hand gestures may fire ("gestures off": the pointer keeps working).</summary>
    public bool GesturesOn { get; private set; } = true;

    /// <summary>The head pointer moves the cursor ("pointer off" or the silent open mouth pause it). Always false with --gesture=hands: there is none.</summary>
    public bool PointerOn { get; private set; } = flag.Mode != GestureMode.Hands && flag.Choices is null or { Head: true };

    /// <summary>Dwell clicks (off by default: "dwell on").</summary>
    public bool DwellOn { get; private set; } = flag.Choices?.Dwell ?? config.Dwell.Enabled;

    public GestureFlag Flag { get; } = flag;

    /// <summary>The one-line notice at start, when the camera is used: the brief's words.</summary>
    public const string CameraNotice = "Camera on. No images are saved.";

    /// <summary>Said for a vision voice command without --gesture.</summary>
    public const string OffNotice = "Gestures are off. Start with --gesture.";

    /// <summary>The same in the app, which has a switch for it.</summary>
    public const string OffInApp = "Face and hands is off. You can turn it on in Features.";

    /// <summary>In the app, when it is on and its models are not on this PC.</summary>
    public const string MissingInApp = "Face and hands isn’t installed. You can find it in Features.";

    /// <summary>In the app, when the head doesn't move the pointer.</summary>
    public const string HeadOffInApp = "Pointing with your head is off. You can turn it on in Face and hands.";

    /// <summary>The app: the user has a switch for pointing with the head, and this is how it stands now. Null: the console.</summary>
    private bool? _headChosen = flag.Choices?.Head;

    /// <summary>The switches on the page "Face and hands" that count while it runs.</summary>
    public void Use(LaneChoices choices)
    {
        // Turned on it points at once; paused by voice or by a gesture it stays paused until then.
        if (choices.Head != _headChosen) PointerOn = choices.Head;
        if (choices.Dwell != _dwellChosen) DwellOn = choices.Dwell;
        (_headChosen, _dwellChosen) = (choices.Head, choices.Dwell);
    }

    private bool? _dwellChosen = flag.Choices?.Dwell;

    /// <summary>Applies a voice command (or the hotkey, as camera on / off). Recenter and calibrate only answer here: the lane does them.</summary>
    public VisionReply Apply(VisionCommand command)
    {
        // The app's answers: nobody there knows what --gesture is.
        if (Flag is { Choices: { } choices, Camera: false }) return new(choices.IsMissing ? MissingInApp : OffInApp, false, true);
        if (_headChosen == false && command is VisionCommand.PointerOn or VisionCommand.PointerOff or VisionCommand.Recenter or VisionCommand.DwellOn
            || Flag is { Choices: not null, Head: false } && command == VisionCommand.Calibrate) return new(HeadOffInApp, false, true);
        switch (command)
        {
            case VisionCommand.CameraOn:
                if (!Flag.Camera) return new("No camera with --gesture=mouse: start with --gesture to use it.", false, true);
                if (CameraOn) return new("The camera is already on.", false);
                CameraOn = true;
                return new(CameraNotice, true);
            case VisionCommand.CameraOff:
                if (!CameraOn) return new(Flag.Camera ? "The camera is already off." : "No camera with --gesture=mouse.", false, !Flag.Camera);
                CameraOn = false;
                return new("Camera off.", true);
            case VisionCommand.GesturesOn:
                if (!Flag.Camera) return new("No gestures with --gesture=mouse: start with --gesture to use them.", false, true);
                if (GesturesOn) return new("Gestures are already on.", false);
                GesturesOn = true;
                return new(CameraOn ? "Gestures on." : "Gestures on. The camera is off: say \"camera on\".", true);
            case VisionCommand.GesturesOff:
                if (!GesturesOn || !Flag.Camera) return new("Gestures are already off.", false);
                GesturesOn = false;
                return new("Gestures off. The pointer keeps working.", true);
            case VisionCommand.PointerOn:
                if (!Flag.Head) return NoHead();
                if (PointerOn) return new("The pointer is already on.", false);
                PointerOn = true;
                return new("Pointer on, from where you look now.", true);
            case VisionCommand.PointerOff:
                if (!Flag.Head) return NoHead();
                if (!PointerOn) return new("The pointer is already paused.", false);
                PointerOn = false;
                return new("Pointer paused.", true);
            case VisionCommand.Recenter:
                if (!Flag.Head) return Flag.Camera ? NoHead() : new("Nothing to recenter with --gesture=mouse.", false, true);
                if (!CameraOn) return new("The camera is off: say \"camera on\" first.", false, true);
                return new("Recentred: where you look now is the middle.", false);
            case VisionCommand.Calibrate:
                if (!Flag.Head) return Flag.Camera ? NoHead() : new("Nothing to calibrate with --gesture=mouse.", false, true);
                if (!CameraOn) return new("The camera is off: say \"camera on\" first.", false, true);
                if (_headChosen == false) return new("Do what the middle of the screen says.", false);
                return new("Calibration: look at each blue dot until its ring is full: the centre, then the four corners.", false);
            case VisionCommand.DwellOn:
                if (!Flag.Head) return new($"No dwell clicks with {Flag.Text}.", false, true);
                if (DwellOn) return new("Dwell clicks are already on.", false);
                DwellOn = true;
                return new("Dwell clicks on: rest the pointer on a control for a second to click it.", true);
            case VisionCommand.DwellOff:
                if (!DwellOn) return new("Dwell clicks are already off.", false);
                DwellOn = false;
                return new("Dwell clicks off.", true);
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command, null);
        }
    }

    /// <summary>What this command would turn off is on now, and does something.</summary>
    public bool IsOn(VisionCommand off) => CameraOn && off switch
    {
        VisionCommand.CameraOff => true,
        VisionCommand.GesturesOff => GesturesOn,
        VisionCommand.PointerOff => PointerOn && Flag.Head,
        VisionCommand.DwellOff => DwellOn && Flag.Head,
        _ => false,
    };

    /// <summary>Pointer, recenter and calibrate without a head pointer: the mouse is the pointer.</summary>
    private VisionReply NoHead() => new($"With {Flag.Text} the pointer is the mouse: there is no head pointer.", false, true);

    /// <summary>The camera goes off by itself (no face for camera.idle_off_minutes, Step 9).</summary>
    public VisionReply IdleOff()
    {
        if (!CameraOn) return new("", false);
        CameraOn = false;
        return new(string.Create(CultureInfo.InvariantCulture, $"Camera off: no face for {config.Camera.IdleOffMinutes:0.#} minutes. Say \"camera on\" to bring it back."), true);
    }

    /// <summary>The camera or its models did not start (Step 3): it is off, as if "camera off" had been said.</summary>
    public void CameraFailed() => CameraOn = false;

    /// <summary>The pointer paused or resumed by a gesture (the silent open mouth).</summary>
    public VisionReply TogglePointer()
    {
        PointerOn = !PointerOn;
        return new(PointerOn ? "Pointer on, from where you look now." : "Pointer paused.", true);
    }
}
