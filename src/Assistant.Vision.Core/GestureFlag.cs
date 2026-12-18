namespace Assistant.Vision;

/// <summary>What --gesture turns on (vision lane, 18 Dec 2026).</summary>
public enum GestureMode
{
    /// <summary>No flag: nothing vision-related loads (no camera, no models, no threads, no commands).</summary>
    Off,
    /// <summary>--gesture=mouse: point and speak with the ordinary mouse. No camera.</summary>
    Mouse,
    /// <summary>--gesture: camera, head pointer, face gestures, point and speak.</summary>
    Face,
    /// <summary>--gesture=all: all of the above plus hand gestures.</summary>
    All,
}

/// <summary>The --gesture flags as given on the command line.</summary>
/// <param name="Mode">What runs.</param>
/// <param name="Record">--gesture-record: also write the numbers-only stream (Step 8).</param>
public sealed record GestureFlag(GestureMode Mode, bool Record)
{
    public static GestureFlag None { get; } = new(GestureMode.Off, false);

    /// <summary>Any vision at all.</summary>
    public bool On => Mode != GestureMode.Off;

    /// <summary>The camera runs (head pointer, face gestures); not with --gesture=mouse.</summary>
    public bool Camera => Mode is GestureMode.Face or GestureMode.All;

    /// <summary>Hand gestures run (--gesture=all).</summary>
    public bool Hands => Mode == GestureMode.All;

    /// <summary>The flag as it was written: "--gesture", "--gesture=mouse", "--gesture=all", or "" when off.</summary>
    public string Text => Mode switch
    {
        GestureMode.Mouse => "--gesture=mouse",
        GestureMode.Face => "--gesture",
        GestureMode.All => "--gesture=all",
        _ => "",
    };

    /// <summary>The flag's value as the vision log writes it: mouse, face or all (off without the flag).</summary>
    public string Wire => Mode switch
    {
        GestureMode.Mouse => "mouse",
        GestureMode.Face => "face",
        GestureMode.All => "all",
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
        if (arg != "--gesture" && !arg.StartsWith("--gesture=", StringComparison.Ordinal)) return false;
        var mode = arg == "--gesture" ? GestureMode.Face : arg["--gesture=".Length..].ToLowerInvariant() switch
        {
            "mouse" => GestureMode.Mouse,
            "all" => GestureMode.All,
            "face" or "on" => GestureMode.Face,
            var other => throw new ArgumentException($"--gesture is --gesture, --gesture=mouse or --gesture=all, not --gesture={other}."),
        };
        if (flag.Mode != GestureMode.Off && flag.Mode != mode)
            throw new ArgumentException($"Give one of --gesture, --gesture=mouse and --gesture=all, not two.");
        applied = flag with { Mode = mode };
        return true;
    }

    /// <summary>Checks the combination once every argument is read.</summary>
    public void Check()
    {
        if (Record && Mode == GestureMode.Off)
            throw new ArgumentException("--gesture-record writes the gesture stream: use it with --gesture, --gesture=mouse or --gesture=all.");
    }
}
