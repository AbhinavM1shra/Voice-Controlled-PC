using VoicePc;
using VoicePc.Execution;
using VoicePc.Feedback;
using BarState = VoicePc.Feedback.BarState;

namespace Assistant.Bar;

/// <summary>How the app itself is doing, as far as the bar shows it.</summary>
public enum BarPhase
{
    /// <summary>The engine starts, for the first time or again.</summary>
    Starting,

    /// <summary>It runs: what the bar shows comes from what happens.</summary>
    Running,

    /// <summary>It runs, and each part is being used once to see whether it answers.</summary>
    Checking,

    /// <summary>It did not start, or has stopped with an error.</summary>
    Stopped,
}

/// <summary>
/// What the bar shows for each state: one table, so that every row can be tested. First comes what the user must know or answer, then what is going
/// on, then what has just happened, and at last how to begin. The words are the design's (design/ui-v8/controls/11-status-bar) wherever it has them.
/// </summary>
public static class BarTable
{
    /// <param name="over">The mouse is over the bar: its buttons are shown, so there is less room.</param>
    public static BarLook Look(BarState s, BarFacts f, bool over = false)
    {
        var look = First(s, f) ?? Going(s, f) ?? Told(s, f) ?? Idle(s, f, over);
        return look with { Chip = look.Chip == BarChip.Off ? BarChip.Off : Chip(s, f), Press = Press(s, f, look) };
    }

    // ---- What the user must know or answer -------------------------------------------------------------------

    private static BarLook? First(BarState s, BarFacts f) => s switch
    {
        _ when f.Phase == BarPhase.Starting => Busy("Starting", "This takes a few seconds"),
        // Meanwhile it works as always.
        { TalkKeyHeld: false, Mic: not MicState.Hearing, Hint: not { Kind: NoticeKind.Question } } when f.Phase == BarPhase.Checking => Busy("Checking everything works", f.Camera is { IsOn: true } ? "Microphone, camera and speech" : "Microphone and speech"),
        _ when f.Phase == BarPhase.Stopped => new($"{f.AppName} has stopped", f.Why, BarSign.Error, "Icon.ErrorFilled") { Chip = BarChip.Off, Button = new("Try again", BarAct.TryAgain) },
        { Problem: not null } => Problem(s),
        { Mic: MicState.MutedInWindows } => new("Your microphone is muted", "Unmute it in Quick Settings or with the mute key", BarSign.Ready, "Icon.MicOff") { Chip = BarChip.Off },
        { Hint.Text: FeedbackModel.SilenceText } => new("No sound from the microphone", "Check that it isn’t muted", BarSign.Warning, "Icon.MicOff") { Chip = BarChip.Off },
        { Hint: { Kind: NoticeKind.Question } question, TalkKeyHeld: false } => f.News switch
        {
            ThumbNotTaken { TooEarly: true } => new("Lower your thumb, then show it again", "It was already up when the question came", BarSign.Info, "Icon.ThumbUp"),
            ThumbNotTaken => new("Say “yes” for this one", $"{(f.Question?.Button.Equals("send", StringComparison.OrdinalIgnoreCase) == true ? "Sending" : "This")} needs your voice, not a thumbs up", BarSign.Info, "Icon.ThumbUp"),
            _ => Info("Waiting for your yes", f.Heard.Length > 0 ? Heard(f.Heard) : f.Question?.Heard is { Length: > 0 } words ? Heard(words) : f.Question is null ? question.Text : ""),
        },
        _ => null,
    };

    // His words for it, in ours where the design has some.
    private static BarLook Problem(BarState s) => s.Problem switch
    {
        "No microphone found" => new("No microphone found", "Plug one in or choose another in General", BarSign.Error, "Icon.MicOff") { Chip = BarChip.Off },
        "No access to the microphone" => new("No access to the microphone", "Allow it in Windows Settings, under Privacy", BarSign.Error, "Icon.MicOff") { Chip = BarChip.Off },
        var other => new(other!, s.Hint?.Text ?? "", BarSign.Error, "Icon.MicOff") { Chip = BarChip.Off },
    };

    // ---- What is going on --------------------------------------------------------------------------------------

    private static BarLook? Going(BarState s, BarFacts f)
    {
        if (s.Mic != MicState.Sleeping && (s.Mic == MicState.Hearing || s.TalkKeyHeld)) return Listening(s, f, speaks: true);
        if (f.Steps is { } steps)
            return Busy($"Step {steps.Done + 1} of {steps.Titles.Count}: {steps.Titles[steps.Done]}", steps.Done + 1 < steps.Titles.Count ? $"Next: {steps.Titles[steps.Done + 1]}" : "Then it’s done") with { Button = Stop };
        // Something newer has been told: the words before it are over.
        if (f.News is not null) return null;
        if (s.Mic == MicState.Sleeping) return null;
        // From the last word until it is done; what a gesture does is over at once.
        var working = s.Caption.Kind == CaptionKind.Recognising || (s.Caption is { Kind: CaptionKind.Final, Decision: null } && !f.HintIsNews) || (s.Now is not null && f.Heard.Length > 0);
        return working ? Busy("Working on it", f.Heard.Length > 0 ? Heard(f.Heard) : "One moment") with { Button = f.IsLong && s.CanStop ? Stop : null } : null;
    }

    private static BarLook Listening(BarState s, BarFacts f, bool speaks) => new("Listening",
        !f.IsSecret && s.Caption is { Kind: CaptionKind.Live, Text.Length: > 0 } live ? live.Text
        : f.Smiled ? "You smiled. Say one thing"
        : speaks && f.Camera is { Gestures: true } ? "Gestures wait while you speak"
        : s.Mode == RecognitionMode.Dictation ? f.App.Length > 0 ? $"Your words will be typed in {f.App}" : "Your words will be typed"
        : s.TalkKeyHeld ? "Let go when you finish"
        : f.Longer == LongerRequests.GettingReady ? LoadsTheModel
        : f.Camera is { IsOn: false } && !speaks ? CameraIsOff
        // The words that help when the user sits in another way than when it was measured. Nobody knew them.
        : f.Camera is { IsOn: true, Points: true } && !speaks ? "Pointer off? Look at the middle and say “recenter”"
        : $"Hands-free is on. Tap {f.TalkKey} twice to stop", BarSign.Listening, "Icon.Mic") { HasLevel = true };

    // ---- What has just happened ----------------------------------------------------------------------------------

    private static BarLook? Told(BarState s, BarFacts f) => f.News switch
    {
        Did did => Did(did, f),
        WordFixed word => new(word.To.Length == 0 ? $"Removed “{word.From}”" : word.From.Length == 0 && !word.Learnt ? $"“{word.To}” is back" : $"Changed “{word.From}” to “{word.To}”", word.Learnt ? $"Now listening for “{word.To}”" : "", BarSign.Success, "Icon.CheckCircleFilled") { Button = word.CanUndo ? new("Undo", BarAct.UndoFix) : null },
        CameraWentOff { Minutes: > 0 and var minutes } => new("Camera turned off", $"No face seen for {minutes:0.#} minute{(minutes == 1 ? "" : "s")}. Say “camera on”", BarSign.Quiet, "Icon.Camera"),
        CameraWentOff off => new("Camera turned off", off.Why, BarSign.Warning, "Icon.Camera"),
        AppAsks { App: var app } => Info($"{(app.Length > 0 ? app : "The app")} wants an answer before it closes", "Say “click save”, “click don’t save” or “click cancel”"),
        WhichOne which => Info(which.Question, "Say its name"),
        SmallNote { Kind: SmallNoteKind.GestureHeld or SmallNoteKind.PointerStuck } held when GestureWords.Held(held) is var (icon, title, small) => new(title, small, BarSign.Info, icon),
        OnlyShortCommands => new("Only short commands work right now", "Try “open Word” or “click Send”", BarSign.Warning),
        AppNote note => App(note, f),
        // Asleep it hears that somebody speaks, and that is no news.
        _ when f.HintIsNews && s.Hint is { } hint && (s.Mic != MicState.Sleeping || hint.Kind is NoticeKind.Warning or NoticeKind.Error) => TwoLines(hint.Text, hint.Kind switch { NoticeKind.Error => BarSign.Error, NoticeKind.Warning => BarSign.Warning, _ => BarSign.Info }),
        _ => null,
    };

    private static BarLook Did(Did did, BarFacts f) => did.Kind switch
    {
        DidKind.Typed => new(did.Words, did.CanUndo ? "Say “scratch that” to remove them" : "", BarSign.Success, "Icon.CheckCircleFilled") { Button = did.CanUndo ? new("Undo", BarAct.Undo) : null },
        DidKind.Volume => new(did.Words, Small(did, f), BarSign.Success, "Icon.Speaker"),
        DidKind.NotHeard => new("Didn’t catch that", "Nothing was done. Try saying it again", BarSign.Warning, "Icon.ArrowClockwise"),
        DidKind.NotTyped => new("Not sure, so nothing was typed", "Say “type that” to type it anyway", BarSign.Warning),
        // 27 Dec 2026: for 17 minutes longer requests were off, and all that was said was "that's not a command".
        DidKind.NotACommand when did.Longer != LongerRequests.Work => new(did.Name.Length > 0 ? $"“{did.Name}” is not a short command" : "That’s not a short command", did.Longer switch
        {
            LongerRequests.Off => "Longer requests are off. Turn them on in Features",
            LongerRequests.GettingReady => "Longer requests are getting ready. I’ll do it in a moment",
            _ => "Longer requests don’t work now: their model doesn’t answer",
        }, BarSign.Warning) { Button = did.Longer == LongerRequests.Off ? new("Features", BarAct.Add) : null },
        // 28 Dec 2026: 20 of 74 sentences were heard too unclearly, and the bar said of each that it is no command.
        DidKind.NotACommand when did.WasUnclear => new("Didn’t hear that clearly", did.Name.Length > 0 ? $"It heard “{did.Name}”. Say it again" : "Nothing was done. Say it again", BarSign.Warning, "Icon.ArrowClockwise"),
        DidKind.NotACommand => new(did.Name.Length > 0 ? $"“{did.Name}” is not a command" : "That’s not a command", did.Why.Length > 0 ? did.Why : "Nothing was done", BarSign.Warning, "Icon.ArrowClockwise"),
        DidKind.NothingDone => new(did.Words, did.Why, BarSign.Warning, "Icon.ArrowClockwise"),
        DidKind.Declined => new("Cancelled", did.Words, BarSign.Quiet, "Icon.CloseOutlined"),
        DidKind.Stopped => new("Stopped", Small(did, f), BarSign.Quiet, "Icon.CloseOutlined"),
        DidKind.NotFound => new(did.Words, did.Why.Length > 0 ? did.Why : "Say “show numbers” to pick it by number", BarSign.Error, "Icon.ErrorFilled"),
        DidKind.OtherWindow => new("Stopped: a different window is in front", "Nothing was clicked. Say it again if you still want it", BarSign.Warning),
        DidKind.CantControl => new("Can’t control this window", "It’s running as administrator", BarSign.Warning),
        DidKind.Failed => new(did.Words, Small(did, f), BarSign.Error, "Icon.ErrorFilled"),
        _ => new(did.Words, Small(did, f), BarSign.Success, "Icon.CheckCircleFilled"),
    };

    // Why, when there is something to say about that; otherwise what it heard.
    private static string Small(Did did, BarFacts f) => did.Why.Length > 0 ? did.Why : f.Heard.Length > 0 ? Heard(f.Heard) : "";

    private static BarLook App(AppNote note, BarFacts f) => note.Kind switch
    {
        AppNoteKind.AlreadyOpen => Info($"{f.AppName} is already open", $"Hold {f.TalkKey} and speak"),
        AppNoteKind.Downloading => Busy($"Getting {note.Name} ready", $"{note.Percent}% done. Short commands work now"),
        AppNoteKind.NotInstalled => new($"{note.Name} isn’t installed", "You can add it in Features", BarSign.Info, "Icon.Download") { Button = new("Add", BarAct.Add) },
        AppNoteKind.UpdateReady => new($"Version {note.Name} is ready", note.Text.Length > 0 ? note.Text : "It installs next time you start", BarSign.Info, "Icon.Update") { Button = new("Restart now", BarAct.Restart) },
        AppNoteKind.Updating => Busy($"Updating to version {note.Name}", "It comes back by itself in a moment") with { Chip = BarChip.Off },
        _ => Info(note.Name, note.Text) with { Button = new("OK", BarAct.Ok) },
    };

    // ---- How to begin ----------------------------------------------------------------------------------------------

    private static BarLook Idle(BarState s, BarFacts f, bool over) => s.Mic switch
    {
        MicState.Starting => Busy("Starting", "This takes a few seconds"),
        MicState.Sleeping when f.PausedByHand => new("Paused", f.WaitsFor.Length > 0 ? $"It goes on when “{f.WaitsFor}” is connected" : $"{WakeUp(s, f)} or press this sign to carry on", BarSign.Quiet, "Icon.Pause"),
        MicState.Sleeping => new("Asleep", $"{WakeUp(s, f)} to start again", BarSign.Quiet, "Icon.Moon"),
        _ when f.MicrophoneGone is { } gone => new($"{(gone.Name.Length > 0 ? $"“{gone.Name}”" : "Your microphone")} isn’t connected", "Use this PC’s microphone, or wait for it", BarSign.Warning, "Icon.Mic"),
        _ when f.HelpIsOpen => new("Here’s what you can say", "Click the cross or say “stop” to close it", BarSign.Success, "Icon.CheckCircleFilled"),
        _ when f.Camera is { IsOn: true, TwoPeople: true } => new("Gestures are paused", "It can see two people", BarSign.Warning, "Icon.FaceSmile"),
        _ when f.Numbers == NumbersShown.Numbers => Info("Numbers are on", "Say a number to click it"),
        _ when f.Numbers == NumbersShown.Grid => Info("The grid is on", "Say a number to look closer, or “click” and a number"),
        _ when s.Spelling is { } spelled => Info(spelled.Length > 0 && !f.IsSecret ? $"Spelled so far: {spelled}" : "Spelling", "Say letters or digits, then “done”"),
        MicState.Listening => Listening(s, f, speaks: false),
        _ when f.Camera is { IsOn: true, Points: true } camera => Info("Pointing is on", camera.Click.Length > 0 ? $"{camera.Click} or say “click this”" : "Say “click this” to click"),
        _ => new("Ready", f.Longer == LongerRequests.GettingReady ? LoadsTheModel : f.Camera is { IsOn: false } ? CameraIsOff : over ? $"Hold {f.TalkKey} and speak" : $"Hold {f.TalkKey} and speak. Tap it twice for hands-free", BarSign.Ready, "Icon.Mic"),
    };

    /// <summary>It was on, so face, head and hands do nothing now. 27 Dec 2026: for six minutes nobody knew.</summary>
    private const string CameraIsOff = "The camera is off. Say “camera on”";

    /// <summary>For about half a minute after the start, or after they were turned on.</summary>
    private const string LoadsTheModel = "Longer requests are getting ready. Short ones work";

    /// <summary>Without hands-free nothing is heard until the key is held, "wake up" neither.</summary>
    private static string WakeUp(BarState s, BarFacts f) => s.HandsFree ? "Say “wake up”" : $"Hold {f.TalkKey} and say “wake up”";

    private static BarChip Chip(BarState s, BarFacts f) => s.Mode switch
    {
        RecognitionMode.Sleep => BarChip.Asleep,
        RecognitionMode.Dictation => BarChip.Dictation,
        RecognitionMode.Spelling => BarChip.Spelling,
        _ when f.Camera is { IsOn: true, Points: true } => BarChip.Pointing,
        _ => BarChip.Commands,
    };

    private static string? Press(BarState s, BarFacts f, BarLook look) => f.Phase is not (BarPhase.Running or BarPhase.Checking) ? null : look switch
    {
        { Icon: "Icon.Moon" or "Icon.Pause", Sign: BarSign.Quiet } => "Wake up",
        { Icon: "Icon.Mic", Sign: BarSign.Ready or BarSign.Listening } => s.HandsFree ? "Turn hands-free off" : "Turn hands-free on",
        _ => null,
    };

    private static BarButton Stop { get; } = new("Stop", BarAct.Stop);

    private static BarLook Busy(string title, string small) => new(title, small, BarSign.Working);

    private static BarLook Info(string title, string small) => new(title, small, BarSign.Info);

    /// <summary>A message of one or more sentences: the first one is the title.</summary>
    private static BarLook TwoLines(string text, BarSign sign)
    {
        var icon = sign == BarSign.Error ? "Icon.ErrorFilled" : "Icon.InfoFilled";
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? new(text.TrimEnd('.'), "", sign, icon) : new(text[..end], text[(end + 2)..].TrimEnd('.'), sign, icon);
    }

    private static string Heard(string words) => $"Heard “{words.TrimEnd('.', ',', ' ')}”";
}
