using VoicePc.Execution;
using VoicePc.Routing;
using VoicePc.Speech;

namespace Assistant.Bar;

/// <summary>What the bar knows besides the partner's state, at one moment.</summary>
public sealed record BarFacts
{
    public string AppName { get; init; } = "";

    public BarPhase Phase { get; init; } = BarPhase.Running;

    /// <summary>Why it has stopped, in the app's words.</summary>
    public string Why { get; init; } = "";

    public string TalkKey { get; init; } = "Right Shift";

    /// <summary>The user has pressed "Pause", and not said "go to sleep".</summary>
    public bool PausedByHand { get; init; }

    /// <summary>The app that dictated words go to; empty: not known.</summary>
    public string App { get; init; } = "";

    /// <summary>The last words that were heard, until somebody speaks again.</summary>
    public string Heard { get; init; } = "";

    /// <summary>The newest thing to tell; null: nothing, or it is over.</summary>
    public BarFact? News { get; init; }

    /// <summary>The partner's own hint is newer than that, so it is not told yet.</summary>
    public bool HintIsNews { get; init; }

    /// <summary>The steps of a longer request that is being done.</summary>
    public Steps? Steps { get; init; }

    /// <summary>It has been busy for a while, so stopping it is worth a button.</summary>
    public bool IsLong { get; init; }

    public NumbersShown Numbers { get; init; }

    /// <summary>The microphone is open for one sentence, because the user smiled.</summary>
    public bool Smiled { get; init; }

    public CameraIs? Camera { get; init; }
}

/// <summary>
/// Keeps <see cref="BarFacts"/>: what lasts until the opposite is said, and what is told for a few seconds. The newest news wins, whether it is ours or
/// a hint of the partner's, and when somebody speaks what was told before is over. Not for more threads than one; the time comes from outside.
/// </summary>
public sealed class BarMemory
{
    /// <summary>After this long there is a "Stop".</summary>
    public static readonly TimeSpan Long = TimeSpan.FromSeconds(1.5);

    private TimeSpan _newsUntil;
    private string _downloading = "";
    private TimeSpan? _busySince;

    public BarFacts Now { get; private set; } = new();

    /// <summary>Another start: what the last engine said is not true of the next.</summary>
    public void Restart()
    {
        Now = new BarFacts { AppName = Now.AppName, Phase = Now.Phase, Why = Now.Why, TalkKey = Now.TalkKey };
        _busySince = null;
    }

    public void Change(Func<BarFacts, BarFacts> change) => Now = change(Now);

    /// <param name="newHint">The partner's model has taken another hint from this event.</param>
    public void Apply(SpeechEvent e, TimeSpan now, bool newHint = false)
    {
        // A question of ours comes as his hint, and its parts come with it.
        if (newHint) Now = Now with { HintIsNews = true, News = null };
        switch (e)
        {
            case InFront front: Now = Now with { App = front.App }; break;
            case NumbersAre numbers: Now = Now with { Numbers = numbers.Shown }; break;
            case ListensOnce once: Now = Now with { Smiled = once.IsOpen }; break;
            case CameraIs camera: Now = Now with { Camera = camera }; break;
            case Steps steps: Now = Now with { Steps = steps.Done < steps.Titles.Count ? steps : null }; break;
            case UtteranceStarted: Now = Now with { News = null, HintIsNews = false, Heard = "" }; break;
            case TranscriptFinal final:
                Now = Now with { Heard = final.Transcript.Text.Trim() };
                _busySince ??= now;
                break;
            case UtteranceRouted routed when routed.Routes.All(r => r is not (CommandRoute or DictationTextRoute or DictationCommandRoute)): _busySince = null; break;
            case PlanQueued: _busySince ??= now; break;
            case PlanFinished: _busySince = null; break;
            case BarFact news: Tell(news, now); break;
        }
        Now = Now with { IsLong = _busySince is { } since && now - since >= Long };
    }

    /// <summary>What is over goes. True: something is different.</summary>
    public bool Tick(TimeSpan now)
    {
        var before = Now;
        if (Now.News is not null && now >= _newsUntil) Now = Now with { News = null };
        Now = Now with { IsLong = _busySince is { } since && now - since >= Long };
        return Now != before;
    }

    private void Tell(BarFact news, TimeSpan now)
    {
        // How far it is changes all the time; it is told once.
        if (news is AppNote { Kind: AppNoteKind.Downloading } further && _downloading == further.Name)
        {
            if (Now.News is AppNote { Kind: AppNoteKind.Downloading }) Now = Now with { News = news };
            return;
        }
        if (news is AppNote { Kind: AppNoteKind.Downloading, Name: var name }) _downloading = name;
        // A thing that did not work ends a longer request, and so does its last step.
        Now = Now with { News = news, HintIsNews = false, Steps = news is Did ? null : Now.Steps };
        _busySince = null;
        _newsUntil = now + news switch
        {
            Did { CanUndo: true } or Did { Kind: not (DidKind.Done or DidKind.Volume or DidKind.Declined or DidKind.Stopped) } or WordFixed or OnlyShortCommands => TimeSpan.FromSeconds(8),
            CameraWentOff => TimeSpan.FromSeconds(12),
            ThumbNotTaken => TimeSpan.FromSeconds(4),
            WhichOne => TimeSpan.FromSeconds(20),
            AppAsks => TimeSpan.FromSeconds(30),
            AppNote { Kind: AppNoteKind.Message or AppNoteKind.UpdateReady } => TimeSpan.FromSeconds(30),
            AppNote { Kind: AppNoteKind.Updating or AppNoteKind.MicrophoneGone } => TimeSpan.FromMinutes(5),
            AppNote { Kind: AppNoteKind.Downloading or AppNoteKind.NotInstalled } => TimeSpan.FromSeconds(12),
            _ => TimeSpan.FromSeconds(6),
        };
    }
}
