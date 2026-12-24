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

    /// <summary>It did not start, or has stopped with an error.</summary>
    Stopped,
}

/// <summary>What the bar knows besides the partner's <see cref="BarState"/>.</summary>
public sealed record BarFacts
{
    public string AppName { get; init; } = "";

    public BarPhase Phase { get; init; }

    /// <summary>Why it has stopped, in the app's words.</summary>
    public string Why { get; init; } = "";

    public string TalkKey { get; init; } = "Right Shift";
}

/// <summary>
/// What the bar shows for each state: one table, so that every row can be tested. First comes what the user must know or answer, then what
/// is going on, then what has just happened, and at last how to begin.
/// </summary>
public static class BarTable
{
    /// <param name="over">The mouse is over the bar: there is less room, because its buttons are shown.</param>
    public static BarLook Look(BarState s, BarFacts f, bool over = false)
    {
        var chip = Chip(s);
        BarLook look = Say(s, f, over);
        return look with { Chip = look.Chip is BarChip.Off ? BarChip.Off : chip, Press = Press(s, f, look) };
    }

    private static BarLook Say(BarState s, BarFacts f, bool over)
    {
        switch (f.Phase)
        {
            case BarPhase.Starting: return Busy("Starting", "This takes a few seconds");
            case BarPhase.Stopped: return new($"{f.AppName} has stopped", f.Why, BarSign.Error, "Icon.ErrorFilled") { Chip = BarChip.Off, Button = new("Try again", BarAct.TryAgain) };
        }
        if (s.Problem is { } problem) return new(problem, s.Hint?.Text ?? "", BarSign.Error, "Icon.MicOff") { Chip = BarChip.Off };
        if (s.Hint is { Kind: NoticeKind.Question } question) return Info("Waiting for your yes", question.Text);
        if (s.Mic == MicState.Hearing || s.TalkKeyHeld) return Listening(s, f);
        if (s.Caption is { Kind: CaptionKind.Recognising } heard) return Busy("Working on it", heard.Text.Length > 0 ? Heard(heard.Text) : "");
        if (s.Now is { } step)
            return step.Of > 1 ? Busy($"Step {step.Number} of {step.Of}: {step.Title}", s.Next is { } next ? $"Next: {next.Title}" : "") with { Button = new("Stop", BarAct.Stop) }
                : Busy("Working on it", s.Caption.Text.Length > 0 ? Heard(s.Caption.Text) : step.Title) with { Button = new("Stop", BarAct.Stop) };
        if (s.Result is { } result) return Result(result, s);
        if (s.Hint is { } hint)
            return hint.Kind switch
            {
                NoticeKind.Error => TwoLines(hint.Text, BarSign.Error, "Icon.ErrorFilled"),
                NoticeKind.Warning => TwoLines(hint.Text, BarSign.Warning, "Icon.InfoFilled"),
                _ => TwoLines(hint.Text, BarSign.Info, "Icon.InfoFilled"),
            };
        return s.Mic switch
        {
            MicState.Starting => Busy("Starting", "This takes a few seconds"),
            MicState.MutedInWindows => new("Your microphone is muted", "Unmute it in Quick Settings or with the mute key", BarSign.Ready, "Icon.MicOff") { Chip = BarChip.Off },
            MicState.Sleeping => new("Asleep", "Say “wake up” to start again", BarSign.Quiet, "Icon.Moon"),
            MicState.Listening => Listening(s, f),
            _ => new("Ready", over ? $"Hold {f.TalkKey} and speak" : $"Hold {f.TalkKey} and speak. Tap it twice for hands-free", BarSign.Ready, "Icon.Mic"),
        };
    }

    private static BarLook Listening(BarState s, BarFacts f) => new("Listening",
        s.Caption is { Kind: CaptionKind.Live, Text.Length: > 0 } live ? live.Text
        : s.TalkKeyHeld ? "Let go when you finish"
        : $"Hands-free is on. Tap {f.TalkKey} twice to stop", BarSign.Listening, "Icon.Mic") { HasLevel = true };

    private static BarLook Result(ResultView result, BarState s)
    {
        var heard = s.Caption is { Kind: CaptionKind.Final, Text.Length: > 0 } said ? Heard(said.Text) : "";
        return result.Kind switch
        {
            ResultKind.Failure => new(result.Text, s.Hint?.Text ?? heard, BarSign.Error, "Icon.ErrorFilled"),
            ResultKind.Cancelled => new(result.Text, heard, BarSign.Quiet, "Icon.CloseOutlined"),
            ResultKind.Info => new(result.Text, s.Hint?.Text ?? heard, BarSign.Info, "Icon.InfoFilled"),
            _ => new(result.Text, s.Hint?.Text ?? heard, BarSign.Success, "Icon.CheckCircleFilled"),
        };
    }

    private static BarChip Chip(BarState s) => s.Mode switch
    {
        RecognitionMode.Sleep => BarChip.Asleep,
        RecognitionMode.Dictation => BarChip.Dictation,
        RecognitionMode.Spelling => BarChip.Spelling,
        _ => BarChip.Commands,
    };

    private static string? Press(BarState s, BarFacts f, BarLook look) => f.Phase != BarPhase.Running ? null
        : look.Icon == "Icon.Moon" ? "Wake up"
        : look.Icon is not ("Icon.Mic" or "Icon.MicOff") || look.Sign is not (BarSign.Ready or BarSign.Listening) ? null
        : s.HandsFree ? "Turn hands-free off" : "Turn hands-free on";

    private static BarLook Busy(string title, string small) => new(title, small, BarSign.Working);

    private static BarLook Info(string title, string small) => new(title, small, BarSign.Info);

    /// <summary>A message of one or more sentences: the first one is the title.</summary>
    private static BarLook TwoLines(string text, BarSign sign, string icon)
    {
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? new(text.TrimEnd('.'), "", sign, icon) : new(text[..end], text[(end + 2)..].TrimEnd('.'), sign, icon);
    }

    private static string Heard(string words) => $"Heard “{words.Trim().TrimEnd('.')}”";
}
