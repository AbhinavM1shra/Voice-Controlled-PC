using VoicePc;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Speech;
using BarState = VoicePc.Feedback.BarState;

namespace Assistant.Bar;

/// <summary>
/// One moment for each state in the design's sheet (design/ui-v8/controls/11-status-bar), as it comes out of <see cref="BarTable"/>: for the pictures,
/// and for the tests, which compare every row with the design. The five states about Windows' permission messages are not built.
/// </summary>
public static class BarExamples
{
    /// <summary>The design's name for the state, and what the bar shows.</summary>
    /// <param name="appName">The app's name, which is only in the app.</param>
    public static IReadOnlyList<(string Name, BarLook Look)> All(string appName) => [.. Rows(appName).Select(r => (r.Name, BarTable.Look(r.State, r.Facts, over: r.Name == "Pointer over it")))];

    public static BarLook Of(string name, string appName) => All(appName).First(e => e.Name == name).Look;

    private static IEnumerable<(string Name, BarState State, BarFacts Facts)> Rows(string appName)
    {
        var time = TimeSpan.Zero;
        var ready = new BarState { Mic = MicState.Ready, Mode = RecognitionMode.Command };
        var held = ready with { Mic = MicState.Hearing, TalkKeyHeld = true, Level = 1 };
        var handsFree = ready with { Mic = MicState.Listening, HandsFree = true, Level = 1 };
        var writes = held with { Mode = RecognitionMode.Dictation };
        var typed = ready with { Mode = RecognitionMode.Dictation };
        var asleep = ready with { Mic = MicState.Sleeping, Mode = RecognitionMode.Sleep, HandsFree = true };
        var asks = ready with { Hint = new(NoticeKind.Question, "Click Send? Say yes or no.") };
        var facts = new BarFacts { AppName = appName, TalkKey = "Right Shift", App = "Notepad" };
        var send = facts with { Heard = "click send" };
        var camera = new CameraIs(time, IsOn: true, Gestures: true, Points: true, TwoPeople: false, "Raise your eyebrows");

        yield return ("Starting", ready, facts with { Phase = BarPhase.Starting });
        yield return ("Ready", ready, facts);
        yield return ("Pointer over it", ready, facts);
        yield return ("Listening", held, facts);
        yield return ("Hands-free", handsFree, facts);
        yield return ("Dictating", writes, facts);
        yield return ("Smiled", handsFree, facts with { Smiled = true });
        yield return ("Asleep", asleep, facts);
        yield return ("Working", ready with { Caption = new(CaptionKind.Final, "Click send", [], 1) }, send);
        yield return ("Doing steps", ready, facts with { Steps = new(time, 1, ["Open Notepad", "Type “Running late”", "Press Ctrl+S"], 1) });
        yield return ("Waiting for yes", asks, send);
        yield return ("Say yes", asks, send with { Question = new Asks(time, 1, 1, AskWhy.Risky, "Click Send", TimeSpan.FromSeconds(10)) { Button = "Send" }, News = new ThumbNotTaken(time, TooEarly: false) });
        yield return ("Thumb too early", asks, send with { News = new ThumbNotTaken(time, TooEarly: true) });
        yield return ("Which one", ready, facts with { News = new WhichOne(time, 1, "The Bold button or the Italic button?") });
        yield return ("App question", ready, facts with { News = new AppAsks(time, "Notepad") });
        yield return ("Numbers on", ready, facts with { Numbers = NumbersShown.Numbers });
        yield return ("Done", ready, send with { News = new Did(time, 1, DidKind.Done, "Clicked Send in Mail") });
        yield return ("Typed", typed, facts with { News = new Did(time, 1, DidKind.Typed, "Typed 17 words in Notepad") { Count = 17, App = "Notepad", CanUndo = true } });
        yield return ("Word fixed", typed, facts with { News = new WordFixed(time, "Ramon", "Rahul", Learnt: true) { CanUndo = true } });
        yield return ("Volume", ready, facts with { Heard = "set the volume to 50", News = new Did(time, 1, DidKind.Volume, "Volume is 50%") });
        yield return ("Pointing", ready, facts with { Camera = camera });
        yield return ("Gestures waiting", writes, facts with { Camera = camera });
        yield return ("Two people", ready, facts with { Camera = camera with { Points = false, TwoPeople = true } });
        yield return ("Camera off", ready, facts with { News = new CameraWentOff(time, 5, "") });
        yield return ("Not heard", ready, facts with { News = new Did(time, 1, DidKind.NotHeard, "") });
        yield return ("Not typed", typed, facts with { News = new Did(time, 1, DidKind.NotTyped, "") });
        yield return ("Cancelled", ready, facts with { News = new Did(time, 1, DidKind.Declined, "Nothing was sent") });
        yield return ("Failed", ready, facts with { News = new Did(time, 1, DidKind.NotFound, "Couldn’t find “Send”") { Name = "Send" } });
        yield return ("Window changed", ready, facts with { News = new Did(time, 1, DidKind.OtherWindow, "") });
        yield return ("Blocked window", ready, facts with { News = new Did(time, 1, DidKind.CantControl, "") });
        yield return ("Short commands only", ready, facts with { News = new OnlyShortCommands(time) });
        yield return ("Muted in Windows", ready with { Mic = MicState.MutedInWindows }, facts);
        yield return ("No sound", ready with { Hint = new(NoticeKind.Warning, FeedbackModel.SilenceText) }, facts);
        yield return ("Checking", ready, facts with { Phase = BarPhase.Checking, Camera = camera with { Points = false } });
        yield return ("Microphone changed", ready, facts with { MicrophoneGone = new AppNote(time, AppNoteKind.MicrophoneGone) { Name = "Headset" } });
        yield return ("Already open", ready, facts with { News = new AppNote(time, AppNoteKind.AlreadyOpen) });
        yield return ("Paused", asleep, facts with { PausedByHand = true });
        yield return ("Downloading", ready, facts with { News = new AppNote(time, AppNoteKind.Downloading) { Name = "longer requests", Percent = 64 } });
        yield return ("Not installed", ready, facts with { News = new AppNote(time, AppNoteKind.NotInstalled) { Name = "Face and hands" } });
        yield return ("Update ready", ready, facts with { News = new AppNote(time, AppNoteKind.UpdateReady) { Name = "1.3" } });
        yield return ("Updating", ready, facts with { News = new AppNote(time, AppNoteKind.Updating) { Name = "1.3" } });
        yield return ("Notice", ready, facts with { News = new AppNote(time, AppNoteKind.Message) { Name = "Dictation in Word has a problem", Text = "A fix is on its way. Notepad works" } });
        yield return ("No microphone", ready with { Mic = MicState.Problem, Problem = "No microphone found" }, facts);
    }
}
