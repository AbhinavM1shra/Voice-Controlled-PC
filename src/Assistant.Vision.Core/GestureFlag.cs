namespace Assistant.Vision;

/// <summary>What --gesture turns on (vision lane, 18 Dec 2026).</summary>
public enum GestureMode
{
    /// <summary>No flag: nothing vision-related loads (no camera, no models, no threads, no commands).</summary>
    Off,
    /// <summary>--gesture=mouse: point and speak with the ordinary mouse. No camera.</summary>
    Mouse,
    /// <summary>
    /// --gesture=face: camera, head pointer, face gestures and the double blink, point and speak; no hand gestures.
    /// Until 21 Dec 2026 this was plain --gesture.
    /// </summary>
    Face,
    /// <summary>
    /// --gesture (and --gesture=all): all of the above plus hand gestures. Since 21 Dec 2026 the hand gestures are
    /// --gesture=hands' touchpad ones, at the pointer the head moves, and two quick blinks click; and plain --gesture
    /// is this mode (the user's ask: the head pointer and the hand gestures together by default).
    /// </summary>
    All,
    /// <summary>
    /// --gesture=hands (21 Dec 2026): the camera and hand gestures only, at the mouse pointer. No head pointer, no
    /// calibration, no face gestures: of the face models only the face detector runs, to see that someone is there.
    /// </summary>
    Hands,
}

/// <summary>The --gesture flags as given on the command line.</summary>
/// <param name="Mode">What runs.</param>
/// <param name="Record">--gesture-record: also write the numbers-only stream (Step 8).</param>
public sealed record GestureFlag(GestureMode Mode, bool Record)
{
    /// <summary>
    /// --gesture-window (21 Dec 2026, for testing): a small live window with the camera's picture, the hand's points
    /// and what the gestures make of it. In memory only; hidden from screenshots.
    /// </summary>
    public bool Window { get; init; }

    /// <summary>What the user has chosen in the app; null: the voice console, where the flag decides everything.</summary>
    public LaneChoices? Choices { get; init; }

    public static GestureFlag None { get; } = new(GestureMode.Off, false);

    /// <summary>Any vision at all.</summary>
    public bool On => Mode != GestureMode.Off;

    /// <summary>The camera runs; not with --gesture=mouse.</summary>
    public bool Camera => Mode is GestureMode.Face or GestureMode.All or GestureMode.Hands;

    /// <summary>The head pointer, its calibration, the face mesh and face gestures run (--gesture, --gesture=face).</summary>
    public bool Head => Mode is GestureMode.Face or GestureMode.All && Choices is null or { Head: true } or { Face: true };

    /// <summary>Hand gestures run (--gesture, --gesture=hands).</summary>
    public bool Hands => Mode is GestureMode.All or GestureMode.Hands && Choices is null or { Hands: true };

    /// <summary>The flag: "--gesture" (also for --gesture=all), "--gesture=face", "--gesture=mouse", "--gesture=hands", or "" when off.</summary>
    public string Text => Mode switch
    {
        GestureMode.Mouse => "--gesture=mouse",
        GestureMode.Face => "--gesture=face",
        GestureMode.All => "--gesture",
        GestureMode.Hands => "--gesture=hands",
        _ => "",
    };

    /// <summary>The flag's value as the vision log writes it: mouse, face, all or hands (off without the flag).</summary>
    public string Wire => Mode switch
    {
        GestureMode.Mouse => "mouse",
        GestureMode.Face => "face",
        GestureMode.All => "all",
        GestureMode.Hands => "hands",
        _ => "off",
    };

    /// <summary>
    /// Reads one command-line argument. True when it is a gesture flag (then <paramref name="flag"/> is the
    /// flag with it applied); false for any other argument. Throws for --gesture=&lt;something else&gt;.
    /// </summary>
    public static bool TryApply(string arg, GestureFlag flag, out GestureFlag applied)
    {
        applied = flag;
        if (arg == "--gesture-record")
        {
            applied = flag with { Record = true };
            return true;
        }
        if (arg == "--gesture-window")
        {
            applied = flag with { Window = true };
            return true;
        }
        if (arg != "--gesture" && !arg.StartsWith("--gesture=", StringComparison.Ordinal)) return false;
        var mode = arg == "--gesture" ? GestureMode.All : arg["--gesture=".Length..].ToLowerInvariant() switch
        {
            "mouse" => GestureMode.Mouse,
            "all" => GestureMode.All,
            "hands" => GestureMode.Hands,
            "face" or "on" => GestureMode.Face,
            var other => throw new ArgumentException($"--gesture is --gesture, --gesture=face, --gesture=mouse or --gesture=hands, not --gesture={other}."),
        };
        if (flag.Mode != GestureMode.Off && flag.Mode != mode)
            throw new ArgumentException($"Give one of --gesture, --gesture=face, --gesture=mouse and --gesture=hands, not two.");
        applied = flag with { Mode = mode };
        return true;
    }

    /// <summary>Checks the combination once every argument is read.</summary>
    public void Check()
    {
        if (Record && Mode == GestureMode.Off)
            throw new ArgumentException("--gesture-record writes the gesture stream: use it with --gesture, --gesture=face, --gesture=mouse or --gesture=hands.");
        if (Window && !Camera)
            throw new ArgumentException("--gesture-window shows the camera: use it with --gesture, --gesture=face or --gesture=hands.");
    }
}
