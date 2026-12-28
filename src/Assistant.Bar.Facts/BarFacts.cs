using VoicePc.Speech;

namespace Assistant.Bar;

/// <summary>
/// Something our own status bar shows and the partner's events don't say. It goes the same way as his, next to them and never in place of one:
/// his model leaves out what it doesn't know, so his bar goes on as before. In memory only, because words of the user can be in it.
/// </summary>
public abstract record BarFact(TimeSpan Time) : SpeechEvent(Time);

/// <summary>This app has the keyboard, so what is dictated goes there.</summary>
/// <param name="IsSecret">A password box has it: the bar shows none of the words, and keeps none.</param>
public sealed record InFront(TimeSpan Time, string App, bool IsSecret = false) : BarFact(Time);

/// <summary>Something on the screen, in real pixels, and the window it is in.</summary>
public sealed record OnScreen(nint Window, int X, int Y, int Width, int Height);

/// <summary>Why it asks before it does something.</summary>
public enum AskWhy
{
    /// <summary>It can't be taken back: a button such as "Send" or "Delete", or keys such as Ctrl+Enter.</summary>
    Risky,
    CloseWindow,

    /// <summary>The program itself quits, with the microphone and the camera.</summary>
    Quit,

    /// <summary>It is not sure that it heard right.</summary>
    Unsure,

    /// <summary>The words are close to a command, and none themselves.</summary>
    DidYouMean,

    /// <summary>In a text box: a command, or words to type?</summary>
    DoOrType,

    /// <summary>A longer text that the language model has written.</summary>
    WrittenText,
}

/// <summary>It asks before it does something, and waits <paramref name="Lasts"/> for the answer.</summary>
/// <param name="Question">The answer has to be for this one: the next question has another number.</param>
/// <param name="Does">What it would do: "Click Send", "Press Ctrl+Enter".</param>
public sealed record Asks(TimeSpan Time, long UtteranceId, int Question, AskWhy Why, string Does, TimeSpan Lasts) : BarFact(Time)
{
    /// <summary>The button it is about; empty: none.</summary>
    public string Button { get; init; } = "";

    /// <summary>The app it is about; empty: not known.</summary>
    public string App { get; init; } = "";

    /// <summary>All steps, when there is more than one: the yes is for all of them.</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>What it heard.</summary>
    public string Heard { get; init; } = "";

    /// <summary>How many words it would type.</summary>
    public int Words { get; init; }

    /// <summary>A thumbs up is not enough.</summary>
    public bool NeedsVoice { get; init; }

    /// <summary>After a yes it does it for these words without asking.</summary>
    public bool Learns { get; init; }

    /// <summary>There was a yes, but not a clear one, so it asks once more.</summary>
    public bool WasUnclear { get; init; }

    /// <summary>Where the button is.</summary>
    public OnScreen? Place { get; init; }
}

/// <summary>The user said yes, and by then the screen was another one: nothing was done, and it can ask again.</summary>
public sealed record AskedInVain(TimeSpan Time, int Question, string Button) : BarFact(Time);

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

    /// <summary>The words were understood, more or less, and there was nothing to do: <see cref="Did.Words"/> and <see cref="Did.Why"/> say why.</summary>
    NothingDone,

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

    /// <summary>The words may be a longer request, and these don't work now: that is why it was not understood.</summary>
    public LongerRequests Longer { get; init; }

    /// <summary>The words were heard too unclearly to be a request: <see cref="Name"/> may not be what was said at all.</summary>
    public bool WasUnclear { get; init; }

    /// <summary>The bar shows it in another way, such as the numbers on the screen. It is only for the list of what was heard.</summary>
    public bool IsQuiet { get; init; }
}

/// <summary>A request with more steps than one. It is over when <paramref name="Done"/> is all of them, or with the next <see cref="Did"/>.</summary>
/// <param name="Titles">"Open Mail", "Type “Running late”".</param>
/// <param name="Done">So many of them are done.</param>
public sealed record Steps(TimeSpan Time, long UtteranceId, IReadOnlyList<string> Titles, int Done) : BarFact(Time);

/// <summary>A word that was typed is another one now, because the user corrected it.</summary>
/// <param name="From">Empty: only what it learnt is known, or the word is back that was taken out.</param>
/// <param name="To">Empty: the word was taken out.</param>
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
/// <param name="Thumbs">A thumb up or down answers a question.</param>
public sealed record CameraIs(TimeSpan Time, bool IsOn, bool Gestures, bool Points, bool TwoPeople, string Click = "", bool Thumbs = false) : BarFact(Time);

/// <summary>A gesture of the face or a hand did something.</summary>
/// <param name="Gesture">The engine's name for it: "raise_eyebrows".</param>
/// <param name="Action">What it did, by the engine's names: "scroll_down".</param>
public sealed record GestureDid(TimeSpan Time, string Gesture, string Action) : BarFact(Time);

public enum SmallNoteKind
{
    /// <summary>"Click this", and nothing there can be clicked.</summary>
    NothingToClick,

    /// <summary>The camera saw a gesture that the user has switched off.</summary>
    GestureIsOff,

    /// <summary>A gesture was made, and did nothing: <see cref="SmallNote.HeldBy"/>. This one is on the bar, too.</summary>
    GestureHeld,

    /// <summary>The pointer that the head moves is at an edge, and the head points further. This one is on the bar, too.</summary>
    PointerStuck,
}

/// <summary>A sentence for the small message of the gestures, where the user is looking. It is there for about three seconds, also while the bar is hidden.</summary>
/// <param name="Gesture">The gesture that is off, by the engine's name: "two_fingers".</param>
public sealed record SmallNote(TimeSpan Time, SmallNoteKind Kind, string Gesture = "") : BarFact(Time)
{
    /// <summary>The place that it is about, in the screen's pixels: the message is next to it. Null: where the gestures' messages always are.</summary>
    public (int X, int Y)? At { get; init; }

    /// <summary>What held the gesture back, by the engine's name: "face_turned_away".</summary>
    public string HeldBy { get; init; } = "";
}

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
public sealed record WhichOne(TimeSpan Time, long UtteranceId, string Question) : BarFact(Time)
{
    /// <summary>Where they are.</summary>
    public IReadOnlyList<OnScreen> Places { get; init; } = [];
}

/// <summary>How the language model is, which longer requests need.</summary>
public enum LongerRequests
{
    /// <summary>It answers; or nothing is known about it yet, and then nothing is said.</summary>
    Work,

    /// <summary>The user has turned them off.</summary>
    Off,

    /// <summary>The model is being loaded, which takes about half a minute.</summary>
    GettingReady,

    /// <summary>They are on, and nothing answers: the model has stopped, or it is not on this PC.</summary>
    DontWork,
}

/// <summary>Longer requests work, or why they don't. It lasts until the next one.</summary>
public sealed record LongerRequestsAre(TimeSpan Time, LongerRequests Now) : BarFact(Time);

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

    /// <summary>It is there again.</summary>
    MicrophoneBack,
}

/// <summary>Something that the app tells on the bar.</summary>
public sealed record AppNote(TimeSpan Time, AppNoteKind Kind) : BarFact(Time)
{
    public string Name { get; init; } = "";

    public string Text { get; init; } = "";

    public int Percent { get; init; }
}

/// <summary>Where the words are in the document in front that it was unsure about. None: nothing is marked now.</summary>
/// <param name="Window">The document's.</param>
public sealed record WordMarks(TimeSpan Time, nint Window, IReadOnlyList<WordMark> Marks) : BarFact(Time);

/// <summary>A word, or its part on one line, in real pixels.</summary>
public sealed record WordMark(Unsure Unsure, double X, double Y, double Width, double Height)
{
    /// <summary>It has just been put right: a green line, for a few seconds.</summary>
    public bool IsFixed { get; init; }
}

/// <summary>How unsure it was of a word that it typed.</summary>
public enum Unsure
{
    No,
    Yes,
    Very,
}
