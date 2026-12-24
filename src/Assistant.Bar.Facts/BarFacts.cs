using VoicePc.Speech;

namespace Assistant.Bar;

/// <summary>
/// Something our own status bar shows and the partner's events don't say. It goes the same way as his, next to them and never in place of one:
/// his model leaves out what it doesn't know, so his bar goes on as before. In memory only, because words of the user can be in it.
/// </summary>
public abstract record BarFact(TimeSpan Time) : SpeechEvent(Time);

/// <summary>This app has the keyboard, so what is dictated goes there.</summary>
public sealed record InFront(TimeSpan Time, string App) : BarFact(Time);

/// <summary>What became of something that was said.</summary>
public enum DidKind
{
    Done,

    /// <summary>Words were typed: <see cref="Did.Count"/> of them, in <see cref="Did.App"/>.</summary>
    Typed,

    /// <summary>"Volume is 50%".</summary>
    Volume,

    /// <summary>It heard something, but not what.</summary>
    NotHeard,

    /// <summary>It was not sure of dictated words, and typed nothing.</summary>
    NotTyped,

    /// <summary>The words are no command. <see cref="Did.Name"/> is what it heard.</summary>
    NotACommand,

    /// <summary>The user said no, or did not answer.</summary>
    Declined,

    /// <summary>The user said "stop".</summary>
    Stopped,

    /// <summary>Nothing on the screen is called <see cref="Did.Name"/>.</summary>
    NotFound,

    /// <summary>Another window was in front than when it was said.</summary>
    OtherWindow,

    /// <summary>The window runs as administrator.</summary>
    CantControl,

    /// <summary>It did not work: <see cref="Did.Why"/>.</summary>
    Failed,
}

/// <summary>What became of something that was said, in the words of the page Activity: "Clicked Send in Mail".</summary>
public sealed record Did(TimeSpan Time, long UtteranceId, DidKind Kind, string Words) : BarFact(Time)
{
    public string App { get; init; } = "";

    public string Name { get; init; } = "";

    public string Why { get; init; } = "";

    public int Count { get; init; }

    /// <summary>"Scratch that" would take it away again.</summary>
    public bool CanUndo { get; init; }
}

/// <summary>A request with more steps than one. It is over when <paramref name="Done"/> is all of them, or with the next <see cref="Did"/>.</summary>
/// <param name="Titles">"Open Mail", "Type “Running late”".</param>
/// <param name="Done">So many of them are done.</param>
public sealed record Steps(TimeSpan Time, long UtteranceId, IReadOnlyList<string> Titles, int Done) : BarFact(Time);

/// <summary>A word that was typed is another one now, because the user corrected it.</summary>
/// <param name="From">Empty: only what it learnt is known.</param>
/// <param name="Learnt">It listens for the new word from now on.</param>
public sealed record WordFixed(TimeSpan Time, string From, string To, bool Learnt) : BarFact(Time)
{
    /// <summary>"Undo" would put the old word back.</summary>
    public bool CanUndo { get; init; }
}

/// <summary>The microphone is open for one sentence, because the user smiled; or no longer.</summary>
public sealed record ListensOnce(TimeSpan Time, bool IsOpen) : BarFact(Time);

/// <summary>What the camera does now.</summary>
/// <param name="IsOn">It takes pictures.</param>
/// <param name="Gestures">Face and hands do something.</param>
/// <param name="Points">The head moves the pointer.</param>
/// <param name="TwoPeople">It sees more than one face, and waits.</param>
/// <param name="Click">What clicks where the head points: "Raise your eyebrows"; empty: only the voice does.</param>
public sealed record CameraIs(TimeSpan Time, bool IsOn, bool Gestures, bool Points, bool TwoPeople, string Click = "") : BarFact(Time);

/// <summary>The camera went off by itself.</summary>
/// <param name="Minutes">Nobody was there for this long; 0: another reason.</param>
/// <param name="Why">What went wrong, otherwise.</param>
public sealed record CameraWentOff(TimeSpan Time, double Minutes, string Why) : BarFact(Time);

/// <summary>A thumbs up that was no answer.</summary>
/// <param name="TooEarly">It was already up when the question came. False: this question needs a spoken yes.</param>
public sealed record ThumbNotTaken(TimeSpan Time, bool TooEarly) : BarFact(Time);

public enum NumbersShown
{
    None,
    Numbers,
    Grid,
}

/// <summary>The numbers or the grid are on the screen, or gone.</summary>
public sealed record NumbersAre(TimeSpan Time, NumbersShown Shown) : BarFact(Time);

/// <summary>An app has its own question on the screen before it closes.</summary>
public sealed record AppAsks(TimeSpan Time, string App) : BarFact(Time);

/// <summary>It asks which of a few things was meant.</summary>
public sealed record WhichOne(TimeSpan Time, long UtteranceId, string Question) : BarFact(Time);

/// <summary>The language model gives no answer, so only the short commands work.</summary>
public sealed record OnlyShortCommands(TimeSpan Time) : BarFact(Time);

/// <summary>What the app itself has to tell, and not what was said.</summary>
public enum AppNoteKind
{
    /// <summary>The app was opened a second time.</summary>
    AlreadyOpen,

    /// <summary><see cref="AppNote.Name"/> is being got: <see cref="AppNote.Percent"/> of it is here.</summary>
    Downloading,

    /// <summary>What was asked for needs a part that is not on this PC: <see cref="AppNote.Name"/>.</summary>
    NotInstalled,

    /// <summary>The version <see cref="AppNote.Name"/> can be installed.</summary>
    UpdateReady,

    /// <summary>The app ends now and comes back as version <see cref="AppNote.Name"/>.</summary>
    Updating,

    /// <summary>A message from whoever makes the app: <see cref="AppNote.Name"/> is its title.</summary>
    Message,

    /// <summary>The chosen microphone, <see cref="AppNote.Name"/>, is not connected.</summary>
    MicrophoneGone,
}

/// <summary>Something that the app tells on the bar.</summary>
public sealed record AppNote(TimeSpan Time, AppNoteKind Kind) : BarFact(Time)
{
    public string Name { get; init; } = "";

    public string Text { get; init; } = "";

    public int Percent { get; init; }
}
