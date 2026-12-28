using VoicePc;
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

    /// <summary>It is paused until this microphone is there; empty: not for that.</summary>
    public string WaitsFor { get; init; } = "";

    /// <summary>The app that dictated words go to; empty: not known.</summary>
    public string App { get; init; } = "";

    /// <summary>The last words that were heard, until somebody speaks again.</summary>
    public string Heard { get; init; } = "";

    /// <summary>The newest thing to tell; null: nothing, or it is over.</summary>
    public BarFact? News { get; init; }

    /// <summary>The partner's own hint is newer than that, so it is not told yet.</summary>
    public bool HintIsNews { get; init; }

    /// <summary>The question that waits for an answer.</summary>
    public Asks? Question { get; init; }

    /// <summary>The chosen microphone is not there, and the user has not said what to do.</summary>
    public AppNote? MicrophoneGone { get; init; }

    /// <summary>"What you can say" is open.</summary>
    public bool HelpIsOpen { get; init; }

    /// <summary>A question whose yes came too late: it can be asked again.</summary>
    public AskedInVain? InVain { get; init; }

    /// <summary>A password box has the keyboard: no words are shown or kept.</summary>
    public bool IsSecret { get; init; }

    /// <summary>What was heard, the newest first. In memory only.</summary>
    public IReadOnlyList<HeardLine> Lines { get; init; } = [];

    /// <summary>The steps of a longer request that is being done.</summary>
    public Steps? Steps { get; init; }

    /// <summary>It has been busy for a while, so stopping it is worth a button.</summary>
    public bool IsLong { get; init; }

    public NumbersShown Numbers { get; init; }

    /// <summary>The microphone is open for one sentence, because the user smiled.</summary>
    public bool Smiled { get; init; }

    public CameraIs? Camera { get; init; }

    /// <summary>Whether longer requests work.</summary>
    public LongerRequests Longer { get; init; }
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

    /// <summary>So many lines are kept of what was heard.</summary>
    public const int LinesKept = 100;

    private TimeSpan _vainUntil, _goneUntil;
    private bool _asleep;
    /// <summary>What was said while a question was open and was no request of its own: the answer, if there is one.</summary>
    private (long Id, string Words)? _reply;

    public BarFacts Now { get; private set; } = new();

    /// <summary>Another start: what the last engine said is not true of the next. Only the camera is on until it says that it is off.</summary>
    public void Restart()
    {
        Now = new BarFacts { AppName = Now.AppName, Phase = Now.Phase, Why = Now.Why, TalkKey = Now.TalkKey, Lines = [.. Now.Lines.Select(l => l with { Id = 0 })], Camera = Now.Camera is { IsOn: true } ? Now.Camera : null };
        (_busySince, _reply, _asleep) = (null, null, false);
    }

    public void Change(Func<BarFacts, BarFacts> change) => Now = change(Now);

    /// <param name="newHint">The partner's model has taken another hint from this event.</param>
    public void Apply(SpeechEvent e, TimeSpan now, bool newHint = false)
    {
        // A question of ours comes as his hint, and its parts come with it.
        if (newHint) Now = Now with { HintIsNews = true, News = null };
        switch (e)
        {
            case InFront front: Now = Now with { App = front.App, IsSecret = front.IsSecret }; break;
            case RoutingModeChanged mode: _asleep = mode.Mode == RecognitionMode.Sleep; break;
            case NumbersAre numbers: Now = Now with { Numbers = numbers.Shown }; break;
            case ListensOnce once: Now = Now with { Smiled = once.IsOpen }; break;
            case CameraIs camera: Now = Now with { Camera = camera }; break;
            case LongerRequestsAre longer: Now = Now with { Longer = longer.Now }; break;
            case GestureDid or SmallNote { Kind: not (SmallNoteKind.GestureHeld or SmallNoteKind.PointerStuck) }: break; // they have a message of their own
            case Steps steps: Now = Now with { Steps = steps.Done < steps.Titles.Count ? steps : null }; break;
            case UtteranceStarted: Now = Now with { News = null, HintIsNews = false, Heard = "", InVain = null }; break;
            case TranscriptFinal final:
                var words = final.Transcript.Text.Trim();
                if (!Now.IsSecret) Now = Now with { Heard = words };
                if (Now.Question is not null && !Now.IsSecret) _reply = (final.Segment.Id, words);
                _busySince ??= now;
                break;
            case UtteranceRouted routed:
                // Nothing came of it, so it must not stand under what a gesture does next.
                if (routed.Text.Length == 0) Now = Now with { Heard = "" };
                if (routed.Routes.All(r => r is not (CommandRoute or DictationTextRoute or DictationCommandRoute))) _busySince = null;
                if (_reply?.Id == routed.UtteranceId) _reply = null; // a request of its own
                if (routed.Text.Trim() is { Length: > 0 } said && !_asleep && !Now.IsSecret) Keep(new HeardLine(routed.UtteranceId, said.TrimEnd('.', ',', ' '), "", "", HeardKind.Done));
                break;
            case PlanQueued: _busySince ??= now; break;
            case PlanFinished plan:
                _busySince = null;
                if (Now.Question?.Question == plan.PlanId) Now = Now with { Question = null };
                break;
            case Asks asks:
                // A request that was understood as a command doesn't bring its words along.
                Now = Now with { Question = asks.Heard.Length > 0 || Now.IsSecret ? asks : asks with { Heard = Now.Heard.TrimEnd('.', ',', ' ') }, News = null, InVain = null };
                _busySince = null;
                _reply = null;
                break;
            case AskedInVain vain: (Now, _vainUntil) = (Now with { InVain = vain }, now + TimeSpan.FromSeconds(20)); break;
            case AppNote { Kind: AppNoteKind.MicrophoneGone } gone: (Now, _goneUntil) = (Now with { MicrophoneGone = gone }, now + BarCards.MicrophoneCard); break;
            case AppNote { Kind: AppNoteKind.MicrophoneBack }: Now = Now with { MicrophoneGone = null }; break;
            case BarFact news:
                if (news is Did did) Became(did);
                if (news is not Did { IsQuiet: true }) Tell(news, now);
                break;
        }
        Now = Now with { IsLong = _busySince is { } since && now - since >= Long };
    }

    /// <summary>What is over goes. True: something is different.</summary>
    public bool Tick(TimeSpan now)
    {
        var before = Now;
        if (Now.News is not null && now >= _newsUntil) Now = Now with { News = null };
        if (Now.Question is { } asks && now >= asks.Time + asks.Lasts) Now = Now with { Question = null };
        // Without an answer it goes on with the PC's own.
        if (Now.MicrophoneGone is not null && now >= _goneUntil) Now = Now with { MicrophoneGone = null };
        if (Now.InVain is not null && now >= _vainUntil) Now = Now with { InVain = null };
        Now = Now with { IsLong = _busySince is { } since && now - since >= Long };
        return Now != before;
    }

    private void Keep(HeardLine line) => Now = Now with { Lines = [line, .. Now.Lines.Where(l => l.Id != line.Id || l.Id == 0).Take(LinesKept - 1)] };

    /// <summary>What became of something in the list.</summary>
    private void Became(Did did)
    {
        if (Now.Lines.FirstOrDefault(l => l.Id == did.UtteranceId && l.Id != 0) is not { } line) return;
        var (outcome, kind) = did.Kind switch
        {
            DidKind.NotHeard => ("Didn’t catch that. Nothing was done", HeardKind.NotCaught),
            DidKind.NotTyped => ("Not sure, so nothing was typed", HeardKind.NotCaught),
            DidKind.NotACommand => ("Not a command. Nothing was done", HeardKind.NotCaught),
            DidKind.NothingDone => (did.Words, HeardKind.NotCaught),
            DidKind.Declined => ("Cancelled", HeardKind.Stopped),
            DidKind.Stopped => ("Stopped", HeardKind.Stopped),
            DidKind.Done or DidKind.Typed or DidKind.Volume => (did.Words, HeardKind.Done),
            _ => (did.Words, HeardKind.Failed),
        };
        Now = Now with { Lines = [.. Now.Lines.Select(l => l == line ? line with { Outcome = outcome, Kind = kind, Answer = _reply?.Words.TrimEnd('.', ',', ' ') ?? line.Answer } : l)] };
        _reply = null;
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
            AppNote { Kind: AppNoteKind.Updating } => TimeSpan.FromMinutes(5),
            AppNote { Kind: AppNoteKind.Downloading or AppNoteKind.NotInstalled } => TimeSpan.FromSeconds(12),
            _ => TimeSpan.FromSeconds(6),
        };
    }
}
