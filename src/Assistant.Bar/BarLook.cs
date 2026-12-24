namespace Assistant.Bar;

/// <summary>The colours of the round sign at the left of the bar.</summary>
public enum BarSign
{
    /// <summary>Grey, with the icon in the colour of the text: the microphone is ready.</summary>
    Ready,

    /// <summary>Grey, and the icon too: nothing to do about it.</summary>
    Quiet,

    /// <summary>The main colour: it listens.</summary>
    Listening,
    Info,
    Success,
    Warning,
    Error,

    /// <summary>A ring that turns, in place of the sign: it is busy.</summary>
    Working,
}

/// <summary>What the chip at the right of the bar says.</summary>
public enum BarChip
{
    Commands,
    Dictation,
    Spelling,
    Pointing,
    Asleep,

    /// <summary>It does not listen.</summary>
    Off,
}

/// <summary>What the button on the bar does.</summary>
public enum BarAct
{
    None,

    /// <summary>What "stop" does.</summary>
    Stop,

    /// <summary>What "scratch that" does.</summary>
    Undo,

    /// <summary>Put the word back that was changed.</summary>
    UndoFix,

    /// <summary>Get the part that is missing.</summary>
    Add,

    /// <summary>Don't listen until the chosen microphone is there.</summary>
    WaitForMicrophone,

    /// <summary>Go on with the PC's own.</summary>
    UseThisMicrophone,

    /// <summary>Restart into the new version.</summary>
    Restart,

    /// <summary>The message was read.</summary>
    Ok,

    /// <summary>It did not start, or has stopped with an error.</summary>
    TryAgain,
}

/// <summary>A button on the bar.</summary>
public sealed record BarButton(string Words, BarAct Does);

/// <summary>What the bar shows at one moment. <see cref="BarTable"/> makes it, and <see cref="BarView"/> draws it.</summary>
/// <param name="Title">The first line.</param>
/// <param name="Small">The line under it.</param>
/// <param name="Icon">The icon's name in the theme; not used while <paramref name="Sign"/> is the ring.</param>
public sealed record BarLook(string Title, string Small, BarSign Sign, string Icon = "Icon.InfoFilled")
{
    public BarChip Chip { get; init; } = BarChip.Commands;

    /// <summary>How loud it is, next to the chip.</summary>
    public bool HasLevel { get; init; }

    public BarButton? Button { get; init; }

    /// <summary>What a click on the sign does, for its tip and for screen readers: "Stop listening". Null: the sign is only a picture.</summary>
    public string? Press { get; init; }
}
