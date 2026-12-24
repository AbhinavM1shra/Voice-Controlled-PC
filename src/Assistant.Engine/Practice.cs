using Assistant.Contracts;

namespace Assistant.Voice;

/// <summary>What became of a sentence in practice.</summary>
public enum PracticeKind
{
    /// <summary>It was no command, or it was heard too unsurely.</summary>
    Nothing,

    /// <summary>It would open or switch to <see cref="PracticeHeard.What"/>. In practice nothing is opened.</summary>
    Opens,

    /// <summary>It clicks <see cref="PracticeHeard.What"/> in the practice window.</summary>
    Clicks,

    ShowsNumbers,

    /// <summary>It is typed: <see cref="PracticeHeard.What"/>.</summary>
    Types,

    Yes,

    No,

    /// <summary>Another command.</summary>
    Other,
}

/// <summary>A sentence that was heard in practice.</summary>
/// <param name="Text">What was heard. It is only for the page that is open: never write it down.</param>
/// <param name="Did">What it does or would do, in the words of Activity.</param>
public sealed record PracticeHeard(string Text, PracticeKind Kind, string What, string Did);

/// <summary>Who wants to know what happens in practice. Everything comes from the engine's threads, which must not be made to wait.</summary>
/// <param name="Level">How loud the microphone is now, in dB below the loudest: -60 to 0. Several times a second.</param>
/// <param name="Heard">Something was said, and dealt with.</param>
/// <param name="Key">The talk key is held or not, and hands-free is on or not.</param>
/// <param name="Camera">What the camera sees, four times a second while it is on.</param>
public sealed record PracticeListener(Action<double> Level, Action<PracticeHeard> Heard, Action<bool, bool> Key, Action<CameraSees> Camera)
{
    /// <summary>How far measuring the head or the face is (<see cref="VoiceEngine.Guide"/>).</summary>
    public Action<FaceProgress> Measured { get; init; } = _ => { };

    /// <summary>A gesture was made while the program guides through its set-up: what it would do, as "scroll_up".</summary>
    public Action<string> GestureMade { get; init; } = _ => { };
}

/// <summary>What a program's own set-up has measured (<see cref="VoiceEngine.Measure"/>).</summary>
public enum FaceStep
{
    Nothing,

    /// <summary>Where the head points, at five dots.</summary>
    Head,

    /// <summary>How far one gesture of the face goes.</summary>
    Gesture,
}

/// <summary>Why measuring came to nothing.</summary>
public enum FaceTrouble
{
    None,
    NoFace,

    /// <summary>The head turned too little, or the gesture was too small to be used.</summary>
    TooSmall,

    /// <summary>The gesture is off, or the camera went off.</summary>
    NotThere,
}

/// <summary>How far measuring is.</summary>
/// <param name="Point">Which of the five dots, from 1.</param>
/// <param name="Progress">Through this dot or this moment: 0 to 1.</param>
/// <param name="Rests">The gesture: the face should be at rest now.</param>
/// <param name="Times">The gesture: how often it has been made.</param>
/// <param name="Level">The gesture: how far it is made now, 0 to 1.</param>
public sealed record FaceProgress(FaceStep Step, int Point, double Progress, bool Rests, int Times, double Level, bool IsDone, FaceTrouble Trouble)
{
    internal static FaceProgress Of(Assistant.Vision.MeasureNow now) => new(now.What == Assistant.Vision.Measuring.Head ? FaceStep.Head : FaceStep.Gesture, now.Point, now.Progress, now.Rests, now.Times, now.Level, now.IsDone, now.Problem switch
    {
        Assistant.Vision.MeasureProblem.None => FaceTrouble.None,
        Assistant.Vision.MeasureProblem.NoFace => FaceTrouble.NoFace,
        Assistant.Vision.MeasureProblem.TooSmall => FaceTrouble.TooSmall,
        _ => FaceTrouble.NotThere,
    });
}

/// <summary>What the camera sees now. No picture is kept or handed on.</summary>
/// <param name="Light">How light the picture is, from 0 (black) to 1.</param>
public sealed record CameraSees(bool Face, bool Hand, double Light);

/// <summary>
/// Practice (24 Dec 2026): what is said while the user learns must never do something in another window. So only what stays in the
/// program's own window is done, and only while that window is in front.
/// </summary>
internal static class PracticeRules
{
    private static readonly HashSet<IntentAction> StaysInside =
    [
        IntentAction.Invoke, IntentAction.Toggle, IntentAction.Expand, IntentAction.Collapse, IntentAction.Focus, IntentAction.ClickPoint, IntentAction.ClickNumber,
        IntentAction.ShowNumbers, IntentAction.Scroll, IntentAction.ScrollPoint, IntentAction.ScrollTo, IntentAction.TypeText, IntentAction.Select, IntentAction.Delete,
        IntentAction.Undo, IntentAction.Redo, IntentAction.NewLine, IntentAction.NewParagraph, IntentAction.SetMode, IntentAction.PauseListening, IntentAction.Stop, IntentAction.Describe,
        IntentAction.AskUser, IntentAction.None,
    ];

    /// <summary>These change nothing but the engine itself, so it doesn't matter what is in front.</summary>
    private static readonly HashSet<IntentAction> Always = [IntentAction.SetMode, IntentAction.PauseListening, IntentAction.Stop, IntentAction.None, IntentAction.AskUser];

    /// <summary>Why it is not done in practice, for the log; null: it is done.</summary>
    /// <param name="oursIsInFront">The window in front belongs to this program.</param>
    /// <param name="pointIsOurs">So does the window under the point where it would click or scroll: that acts on whatever is there.</param>
    /// <param name="spokenAtOurs">So does the window that the words were spoken at: dictation goes back to that one, and brings it to the front.</param>
    public static string? WhyNot(IntentAction action, bool oursIsInFront, bool pointIsOurs = true, bool spokenAtOurs = true) =>
        !StaysInside.Contains(action) ? "practice: only what stays in this window is done"
        : Always.Contains(action) ? null
        : !oursIsInFront ? "practice: another window is in front"
        : !pointIsOurs ? "practice: that point is in another window"
        : !spokenAtOurs ? "practice: it was said to another window"
        : null;

    public static PracticeHeard Of(string heard, IReadOnlyList<Intent> intents, bool acts, bool? yes)
    {
        // With or without acting it is the wish that counts: "open Word" is right, and nothing is opened.
        var first = intents.FirstOrDefault(i => i.Kind != IntentKind.None);
        var did = first is null ? ActivityWords.Nothing : ActivityWords.Would([first]);
        if (first is null) return yes is { } answer ? new(heard, answer ? PracticeKind.Yes : PracticeKind.No, "", did) : new(heard, PracticeKind.Nothing, "", did);
        var what = first.Target?.Name ?? "";
        return first.Action switch
        {
            _ when ActivityWords.IsTyping(first) => new(heard, PracticeKind.Types, string.Join(" ", intents.Select(ActivityWords.TextOf).OfType<string>()), did),
            IntentAction.OpenApp or IntentAction.SwitchApp => new(heard, PracticeKind.Opens, first.Args["app"]?.GetValue<string>() ?? "", did),
            IntentAction.Invoke or IntentAction.Toggle or IntentAction.ClickPoint or IntentAction.ClickNumber or IntentAction.Focus => new(heard, PracticeKind.Clicks, what, did),
            IntentAction.ShowNumbers => new(heard, PracticeKind.ShowsNumbers, "", did),
            _ => new(heard, PracticeKind.Other, what, did),
        };
    }
}
