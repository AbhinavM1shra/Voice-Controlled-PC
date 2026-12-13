using System.Globalization;
using VoicePc.Execution;
using VoicePc.Routing;
using VoicePc.Speech;

namespace VoicePc.Feedback;

/// <summary>Layer 9 settings.</summary>
public sealed record FeedbackOptions
{
    /// <summary>The talk key's name as users know it ("Right Shift").</summary>
    public string TalkKeyName { get; init; } = "Right Shift";

    /// <summary>Push-to-talk is available (false for a WAV replay).</summary>
    public bool PushToTalk { get; init; } = true;

    /// <summary>Steps will only be shown, not carried out (shows the PREVIEW badge from the start).</summary>
    public bool Preview { get; init; }

    /// <summary>How long the final caption stays after its decision.</summary>
    public TimeSpan CaptionHold { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>How long a plan's result stays.</summary>
    public TimeSpan ResultHold { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>How long a hint stays (errors, warnings and questions stay longer).</summary>
    public TimeSpan HintHold { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Errors, warnings and questions without their own duration.</summary>
    public TimeSpan NoticeHold { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Listening must stay muted this long before the bar says so, so the short mute around an earcon
    /// does not flicker the microphone button.
    /// </summary>
    public TimeSpan MutedAfter { get; init; } = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// Listening that hears only digital silence for this long gets "No sound from the microphone"
    /// (a mute Windows does not report, such as one inside the audio driver). Also the shortest
    /// talk-key hold, lookback included, that gets it when the hold ends sooner.
    /// </summary>
    public TimeSpan SilenceWarning { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Give up waiting for a final transcript after this long (the caption goes idle).</summary>
    public TimeSpan RecognisingTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Below this confidence an unknown command gets "Didn't catch that clearly".</summary>
    public float LowConfidence { get; init; } = 0.5f;

    /// <summary>History lines kept.</summary>
    public int HistoryLength { get; init; } = 30;
}

/// <summary>
/// Layer 9's state (architecture doc: "The user must always see what was heard, which mode is on and
/// what happened"). Fed every event of the pipeline — Layers 2–4 through <c>RoutingHost.Events</c>,
/// plan and step events from the <c>PlanRunner</c>, notices from anywhere — it keeps what the status
/// bar shows and returns, per event, the earcons and screen-reader announcements to give.
/// </summary>
/// <remarks>
/// <para>The caption follows each utterance: live partial text while the user speaks, "recognising"
/// once they stop, then the committed transcript with the parts that were commands marked, and the
/// router's decision ("2 commands", "Text + 1 command"). When a plan with commands runs, the bar
/// shows the step running now and the next one ("Now: Open Chrome · Next: Close Edge"), then the
/// result. Hints explain the router's choices in plain words, as the doc's "Did you mean…?" does for
/// Layer 5: text that sounded like a command but had no pause around it, a phrase that was not heard
/// clearly, a word that is not a letter while spelling.</para>
/// <para>Not thread-safe: call it from one thread (the UI thread). Pass the current MonoClock time to
/// <see cref="Apply"/>, <see cref="Tick"/> and <see cref="Snapshot"/>, so tests can drive time.</para>
/// </remarks>
public sealed class FeedbackModel
{
    private static readonly IReadOnlyList<FeedbackCue> NoCues = [];

    /// <summary>Shown when the user tries to talk while Windows has the microphone muted.</summary>
    public const string MutedText = "Your microphone is muted. Unmute it with the mic-mute key or in Quick Settings, then try again.";

    /// <summary>Shown when listening hears only digital silence (a mute Windows does not report).</summary>
    public const string SilenceText = "No sound from the microphone. Is it muted? Check the mic-mute key or Quick Settings.";

    private static readonly HintView MutedHint = new(NoticeKind.Warning, MutedText);
    private static readonly HintView SilenceHint = new(NoticeKind.Warning, SilenceText);
    private static readonly TimeSpan EarconRepeat = TimeSpan.FromSeconds(1.5);

    private readonly FeedbackOptions options;
    private readonly SortedDictionary<long, PlanState> plans = [];
    private readonly LinkedList<HistoryEntry> history = new();
    private readonly Dictionary<long, float?> confidences = [];

    private CaptureStatus? capture;
    private string? problem;
    private string? problemDetail;
    private bool activationKnown;
    private bool talkKey;
    private bool handsFree;
    private bool gateOpen;
    private bool muted;
    private TimeSpan mutedSince;
    private double level;
    private RecognitionMode mode;
    private ModePolicy policy = ModePolicy.Auto;
    private bool modeKnown;
    private long? openUtterance;
    private Caption caption = Caption.Idle;
    private TimeSpan captionSince;
    private TimeSpan captionUntil;
    private ResultView? result;
    private TimeSpan resultUntil;
    private HintView? hint;
    private TimeSpan hintSince;
    private TimeSpan hintUntil;
    private long? hintUtterance;
    private string? spelling;
    private bool preview;
    private bool help;
    private TimeSpan? silentSince;
    private Earcon lastEarcon;
    private TimeSpan? lastEarconAt;

    public FeedbackModel(FeedbackOptions? options = null, RecognitionMode startMode = RecognitionMode.Command, bool followsFocus = true)
    {
        this.options = options ?? new FeedbackOptions();
        preview = this.options.Preview;
        mode = startMode;
        policy = followsFocus ? ModePolicy.Auto : ModePolicy.Manual;
    }

    public FeedbackOptions Options => options;

    /// <summary>The current mode (as last announced by Layer 4).</summary>
    public RecognitionMode Mode => mode;

    public ModePolicy Policy => policy;

    public bool HandsFree => handsFree;

    /// <summary>An utterance is open (speech detected and not yet ended).</summary>
    public bool Hearing => openUtterance is not null;

    public bool HelpVisible => help;

    public void ShowHelp() => help = true;

    public void HideHelp() => help = false;

    public void ToggleHelp() => help = !help;

    /// <summary>
    /// The question on show was answered from the bar (its Yes or No button): take it down now rather
    /// than when its hold runs out. False when no question is showing.
    /// </summary>
    public bool DismissQuestion()
    {
        if (hint is not { Kind: NoticeKind.Question })
        {
            return false;
        }
        hint = null;
        return true;
    }

    /// <summary>Takes in one event; returns the earcons and announcements it calls for (usually none).</summary>
    public IReadOnlyList<FeedbackCue> Apply(SpeechEvent e, TimeSpan now)
    {
        // The frequent ones first, without allocating.
        switch (e)
        {
            case InputLevel l:
                level = Math.Clamp((l.RmsDbfs + 65.0) / 45.0, 0, 1);
                gateOpen = l.GateOpen;
                return OnLevel(l, now);
            case UtteranceAudio:
                return NoCues;
            case TranscriptPartial p:
                if (caption.UtteranceId == p.UtteranceId && caption.Kind is CaptionKind.Live or CaptionKind.Recognising)
                {
                    caption = caption with { Text = p.Text };
                }
                return NoCues;
        }

        var cues = new List<FeedbackCue>();
        switch (e)
        {
            case CaptureStatusChanged c:
                OnCapture(c.Status, now, cues);
                break;
            case ActivationChanged a:
                OnActivation(a, now, cues);
                break;
            case ListeningEnded le:
                OnListeningEnded(le, now, cues);
                break;
            case UtteranceStarted s:
                openUtterance = s.UtteranceId;
                caption = new Caption(CaptionKind.Live, "", [], s.UtteranceId);
                captionSince = now;
                if (hint is { Kind: NoticeKind.Info or NoticeKind.Hint })
                {
                    hint = null; // the user has moved on
                }
                break;
            case UtteranceEnded u:
                OnUtteranceEnded(u.Segment, now);
                break;
            case TranscriptFinal f:
                OnFinal(f, now);
                break;
            case UtteranceRouted ur:
                OnRouted(ur, now);
                break;
            case ControlRoute ctl:
                if (ctl.Action == ControlAction.Stop)
                {
                    help = false;
                    SetResult(new ResultView(ResultKind.Cancelled, "Stopped"), now);
                    cues.Add(Cue(Earcon.None, "Stopped", now));
                }
                break;
            case SpellingRoute sp:
                OnSpelling(sp, now, cues);
                break;
            case CommandRoute { Match.Id: CommandIds.WhatCanISay }:
                help = true;
                break;
            case RoutingModeChanged m:
                OnModeChanged(m, now, cues);
                break;
            case RecognitionError err:
                if (caption.UtteranceId == err.UtteranceId && caption.Kind != CaptionKind.Final)
                {
                    caption = Caption.Idle;
                }
                SetHint(new HintView(NoticeKind.Error, $"Speech recognition failed: {err.Message}"), now, options.NoticeHold);
                cues.Add(Cue(Earcon.Error, "Speech recognition failed", now, important: true));
                break;
            case PlanQueued pq:
                plans[pq.PlanId] = new PlanState(pq);
                preview |= pq.Preview;
                break;
            case StepStarted ss:
                if (Step(ss.PlanId, ss.Index) is { } started)
                {
                    started.Status = StepStatus.Running;
                }
                break;
            case StepFinished sf:
                OnStepFinished(sf, now, cues);
                break;
            case PlanFinished pf:
                OnPlanFinished(pf, now, cues);
                break;
            case UserNotice n:
                SetHint(new HintView(n.Kind, n.Text), now,
                    n.Duration ?? (n.Kind is NoticeKind.Error or NoticeKind.Warning or NoticeKind.Question ? options.NoticeHold : options.HintHold));
                hintUtterance = n.UtteranceId;
                cues.Add(n.Kind switch
                {
                    NoticeKind.Error => Cue(Earcon.Error, n.Text, now, important: true),
                    NoticeKind.Question => Cue(Earcon.Attention, n.Text, now, important: true),
                    _ => Cue(Earcon.None, n.Text, now),
                });
                break;
        }
        cues.RemoveAll(c => c.Earcon == Earcon.None && c.Announcement is null);
        return cues.Count == 0 ? NoCues : cues;
    }

    /// <summary>Lets timed things expire (the final caption, results, hints). Returns true when the bar should redraw.</summary>
    public bool Tick(TimeSpan now)
    {
        bool changed = false;
        if (caption.Kind == CaptionKind.Final && now >= captionUntil && openUtterance is null)
        {
            caption = Caption.Idle;
            changed = true;
        }
        if (caption.Kind == CaptionKind.Recognising && now - captionSince >= options.RecognisingTimeout)
        {
            caption = Caption.Idle;
            changed = true;
        }
        if (result is not null && now >= resultUntil)
        {
            result = null;
            changed = true;
        }
        if (hint is not null && now >= hintUntil)
        {
            hint = null;
            changed = true;
        }
        return changed || muted;
    }

    /// <summary>What the bar shows now.</summary>
    public BarState Snapshot(TimeSpan now)
    {
        var mic = MicNow(now);
        var (current, next, more) = Queue();
        return new BarState
        {
            Mic = mic,
            MicLabel = MicLabel(mic),
            Level = mic is MicState.Listening or MicState.Hearing ? level : 0,
            HandsFree = handsFree,
            TalkKeyHeld = talkKey,
            Mode = mode,
            FollowsFocus = policy == ModePolicy.Auto,
            ModeLabel = CommandText.ModeName(mode),
            Caption = caption,
            IdleText = IdleText(mic),
            Now = current,
            Next = next,
            MoreQueued = more,
            Result = result,
            Hint = problem is not null && problemDetail is not null ? new HintView(NoticeKind.Error, problemDetail) : hint,
            QuestionLeft = hint is { Kind: NoticeKind.Question } && problem is null && hintUntil > now ? hintUntil - now : TimeSpan.Zero,
            QuestionHold = hint is { Kind: NoticeKind.Question } && problem is null ? hintUntil - hintSince : TimeSpan.Zero,
            Spelling = mode == RecognitionMode.Spelling ? spelling ?? "" : null,
            Problem = problem,
            Preview = preview,
            HelpVisible = help,
            CanStop = openUtterance is not null || plans.Count > 0,
            History = history.ToArray(),
        };
    }

    // ---- Microphone and listening ----

    private void OnCapture(CaptureStatus status, TimeSpan now, List<FeedbackCue> cues)
    {
        string? before = problem;
        bool wasMuted = DeviceMuted;
        capture = status;
        (problem, problemDetail) = status.State switch
        {
            MicrophoneState.AccessDenied => ("No access to the microphone", status.Detail),
            MicrophoneState.NoDevice => ("No microphone found", status.Detail),
            // A stop with a reason other than the end of a replayed file is a failure (the router reports its errors this way).
            MicrophoneState.Stopped when status.Detail is { Length: > 0 } d && d != "End of file" => ("Voice control stopped", d),
            _ => ((string?)null, (string?)null),
        };
        if (problem is not null && problem != before)
        {
            cues.Add(Cue(Earcon.Error, problemDetail is null ? problem : $"{problem}. {problemDetail}", now, important: true));
        }
        else if (problem is null && before is not null && status.State == MicrophoneState.Capturing)
        {
            cues.Add(Cue(Earcon.None, "Microphone ready", now));
        }

        if (DeviceMuted && !wasMuted)
        {
            cues.Add(Cue(Earcon.None, "Microphone muted", now));
        }
        else if (!DeviceMuted && wasMuted)
        {
            if (hint == MutedHint || hint == SilenceHint)
            {
                hint = null;
            }
            if (status.State == MicrophoneState.Capturing)
            {
                cues.Add(Cue(Earcon.None, "Microphone on", now));
            }
        }
    }

    /// <summary>Windows reports the microphone muted (only meaningful while capturing).</summary>
    private bool DeviceMuted => capture is { State: MicrophoneState.Capturing, DeviceMuted: true };

    /// <summary>
    /// A mute Windows does not report (inside the driver, say) still reaches us as digital silence: warn
    /// once listening has heard nothing else for <see cref="FeedbackOptions.SilenceWarning"/>, and take
    /// the warning back as soon as any sound arrives.
    /// </summary>
    private IReadOnlyList<FeedbackCue> OnLevel(InputLevel l, TimeSpan now)
    {
        if (l.RmsDbfs >= ListeningEnded.SilenceDbfs)
        {
            silentSince = null;
            if (hint == SilenceHint)
            {
                hint = null; // the microphone works again
            }
            return NoCues;
        }
        if (!l.GateOpen || DeviceMuted)
        {
            silentSince = null; // the muted state already says why; not listening, nothing to warn about
            return NoCues;
        }
        silentSince ??= now;
        if (now - silentSince.Value < options.SilenceWarning || hint == SilenceHint)
        {
            return NoCues;
        }
        return [WarnSilence(now)];
    }

    /// <summary>A talk-key hold too short for the live check that still heard only digital silence.</summary>
    private void OnListeningEnded(ListeningEnded le, TimeSpan now, List<FeedbackCue> cues)
    {
        silentSince = null;
        if (le.Silent && le.Utterances == 0 && le.Duration >= options.SilenceWarning && !DeviceMuted && hint != SilenceHint)
        {
            cues.Add(WarnSilence(now));
        }
    }

    private FeedbackCue WarnSilence(TimeSpan now)
    {
        SetHint(SilenceHint, now, options.NoticeHold);
        return Cue(Earcon.Error, SilenceText, now, important: true);
    }

    private void OnActivation(ActivationChanged a, TimeSpan now, List<FeedbackCue> cues)
    {
        bool known = activationKnown;
        bool wasHandsFree = handsFree;
        bool wasTalkKey = talkKey;
        talkKey = a.TalkKeyHeld;
        handsFree = a.HandsFree;
        gateOpen = a.GateOpen;
        if (a.Muted && !muted)
        {
            mutedSince = now;
        }
        muted = a.Muted;
        activationKnown = true;
        bool startedListening = talkKey && !wasTalkKey || handsFree && !wasHandsFree;
        if (startedListening && DeviceMuted)
        {
            // Nothing can be heard: say so instead of "Listening".
            SetHint(MutedHint, now, options.NoticeHold);
            cues.Add(Cue(Earcon.Error, MutedText, now, important: true));
            return;
        }
        if (known && handsFree != wasHandsFree && mode != RecognitionMode.Sleep)
        {
            cues.Add(handsFree
                ? Cue(Earcon.ListeningOn, "Listening", now)
                : Cue(Earcon.ListeningOff, "Stopped listening", now));
        }
    }

    private MicState MicNow(TimeSpan now)
    {
        if (problem is not null)
        {
            return MicState.Problem;
        }
        if (capture is null && !activationKnown || capture?.State is MicrophoneState.Starting or MicrophoneState.Reconnecting)
        {
            return MicState.Starting;
        }
        if (DeviceMuted)
        {
            return MicState.MutedInWindows;
        }
        if (mode == RecognitionMode.Sleep)
        {
            return MicState.Sleeping;
        }
        if (muted && now - mutedSince >= options.MutedAfter)
        {
            return MicState.Muted;
        }
        if (openUtterance is not null)
        {
            return MicState.Hearing;
        }
        return gateOpen || talkKey || handsFree ? MicState.Listening : MicState.Ready;
    }

    private string MicLabel(MicState mic) => mic switch
    {
        MicState.Problem => "Microphone problem",
        MicState.MutedInWindows => "Microphone muted",
        MicState.Starting => capture?.State == MicrophoneState.Reconnecting ? "Reconnecting" : "Starting",
        MicState.Sleeping => "Sleeping",
        MicState.Muted => "Paused",
        MicState.Hearing => "Hearing you",
        MicState.Listening => talkKey ? "Listening" : "Listening (hands-free)",
        _ => options.PushToTalk ? $"Not listening. Hold {options.TalkKeyName} to talk" : "Not listening",
    };

    private string IdleText(MicState mic) => mic switch
    {
        MicState.Problem => problem!,
        MicState.MutedInWindows => "Microphone muted · unmute it with the mic-mute key or in Quick Settings",
        MicState.Starting => capture?.State == MicrophoneState.Reconnecting ? "Reconnecting to the microphone…" : "Starting…",
        MicState.Sleeping => "Sleeping · say “wake up”",
        MicState.Muted => "Paused while sound plays",
        MicState.Ready when capture?.State == MicrophoneState.Stopped => "Stopped",
        MicState.Ready => options.PushToTalk
            ? $"Hold {options.TalkKeyName} and speak · double-tap it for hands-free"
            : "Not listening",
        _ => mode switch
        {
            RecognitionMode.Command => "Listening · say a command, like “open Notepad”",
            RecognitionMode.Dictation => "Listening · dictate, or pause and say a command like “new line”",
            RecognitionMode.Spelling => "Spelling · say letters or digits, then “done”",
            _ => "Listening",
        },
    };

    // ---- Utterances: caption, decision, hints, history ----

    private void OnUtteranceEnded(AudioSegment segment, TimeSpan now)
    {
        if (openUtterance == segment.Id)
        {
            openUtterance = null;
        }
        if (caption.UtteranceId == segment.Id && caption.Kind == CaptionKind.Live)
        {
            if (segment.EndReason == SegmentEndReason.Cancelled)
            {
                caption = Caption.Idle;
            }
            else
            {
                caption = caption with { Kind = CaptionKind.Recognising };
                captionSince = now;
            }
        }
    }

    private void OnFinal(TranscriptFinal f, TimeSpan now)
    {
        long id = f.Segment.Id;
        if (confidences.Count > 64)
        {
            confidences.Clear();
        }
        confidences[id] = f.Transcript.Confidence;
        // While a newer utterance is being spoken its live caption stays; this one still reaches the history.
        if (openUtterance is null || openUtterance == id || caption.UtteranceId == id)
        {
            caption = new Caption(CaptionKind.Final, f.Transcript.Text, [], id);
            captionSince = now;
            captionUntil = now + options.CaptionHold;
        }
    }

    private void OnRouted(UtteranceRouted ur, TimeSpan now)
    {
        float? confidence = confidences.Remove(ur.UtteranceId, out var c) ? c : null;
        bool nothing = ur.Routes.Count == 0 || ur.Routes.All(r => r is IgnoredRoute { Reason: RouteReason.Empty });
        var decision = Decide(ur.Routes);
        if (caption.UtteranceId == ur.UtteranceId && caption.Kind == CaptionKind.Final)
        {
            caption = nothing ? Caption.Idle : caption with { Parts = Parts(ur.Routes), Decision = decision };
            captionUntil = now + options.CaptionHold;
        }
        if (RouteHint(ur.Routes, confidence) is { } h)
        {
            SetHint(h, now, options.HintHold);
        }
        if (!nothing && decision is not null)
        {
            string outcome = decision.Detail is { } detail ? $"{decision.Label}: {detail}" : decision.Label;
            history.AddFirst(new HistoryEntry(ur.UtteranceId, now, ur.Text, outcome,
                decision.Kind is DecisionKind.Ignored or DecisionKind.UnknownCommand ? ResultKind.Info : ResultKind.Success));
            while (history.Count > Math.Max(1, options.HistoryLength))
            {
                history.RemoveLast();
            }
        }
    }

    private static IReadOnlyList<CaptionPart> Parts(IReadOnlyList<RouteEvent> routes) => routes
        .Select(r => r switch
        {
            DictationTextRoute t => new CaptionPart(t.Text.Trim(), PartKind.Text),
            CommandRoute or DictationCommandRoute => new CaptionPart(CommandText.Spoken(r.Text), PartKind.Command),
            ControlRoute => new CaptionPart(CommandText.Spoken(r.Text), PartKind.Control),
            SpellingRoute => new CaptionPart(r.Text.Trim(), PartKind.Spelling),
            _ => new CaptionPart(r.Text.Trim(), PartKind.Ignored),
        })
        .Where(p => p.Text.Length > 0)
        .ToArray();

    /// <summary>The label beside the final caption.</summary>
    internal static Decision? Decide(IReadOnlyList<RouteEvent> routes)
    {
        if (routes.Count == 0)
        {
            return null;
        }
        var commands = routes.OfType<CommandRoute>().ToList();
        int dictationCommands = routes.OfType<DictationCommandRoute>().Count();
        var texts = routes.OfType<DictationTextRoute>().ToList();
        if (commands.Count > 0 && texts.Count == 0 && dictationCommands == 0)
        {
            if (commands.Count > 1)
            {
                return new Decision(DecisionKind.Command, $"{commands.Count} commands");
            }
            return commands[0].Match is null
                ? new Decision(DecisionKind.UnknownCommand, "Not a known command")
                : new Decision(DecisionKind.Command, "Command");
        }
        int allCommands = commands.Count + dictationCommands;
        if (texts.Count > 0 && allCommands == 0)
        {
            string? why = texts.Select(t => t.Reason switch
            {
                RouteReason.TypeEscape => "you said “type”",
                RouteReason.ShiftEscape => "Shift was held",
                _ => null,
            }).FirstOrDefault(w => w is not null);
            return new Decision(DecisionKind.Text, "Text", why);
        }
        if (texts.Count > 0)
        {
            return new Decision(DecisionKind.TextAndCommands, $"Text + {allCommands} command{(allCommands == 1 ? "" : "s")}");
        }
        if (dictationCommands > 0)
        {
            return new Decision(DecisionKind.DictationCommand, allCommands == 1 ? "Dictation command" : $"{allCommands} dictation commands");
        }
        if (routes.OfType<SpellingRoute>().Any())
        {
            return new Decision(DecisionKind.Spelling, "Spelling");
        }
        if (routes.OfType<ControlRoute>().FirstOrDefault() is { } control)
        {
            return new Decision(DecisionKind.Control, CommandText.Title(control.Action));
        }
        var ignored = routes.OfType<IgnoredRoute>().FirstOrDefault();
        return new Decision(DecisionKind.Ignored, "Ignored", ignored?.Detail);
    }

    /// <summary>Explains a routing choice the user may not expect, in plain words.</summary>
    private HintView? RouteHint(IReadOnlyList<RouteEvent> routes, float? confidence)
    {
        foreach (var r in routes)
        {
            switch (r)
            {
                case DictationTextRoute { Reason: RouteReason.NotIsolated }:
                    return new HintView(NoticeKind.Hint, "Typed as text. To run a command while dictating, pause before and after it.");
                case DictationTextRoute { Reason: RouteReason.LowConfidence }:
                    return new HintView(NoticeKind.Hint, "Typed as text: it sounded like a command, but not clearly. Say it again on its own.");
                case IgnoredRoute { Reason: RouteReason.Empty }:
                    return new HintView(NoticeKind.Info, "Didn't catch that. Try again.");
                case IgnoredRoute { Reason: RouteReason.Sleeping }:
                    return new HintView(NoticeKind.Info, "Sleeping. Say “wake up” to continue.");
                case IgnoredRoute { Reason: RouteReason.Spelling } ig:
                    return new HintView(NoticeKind.Hint, $"{Capitalise(ig.Detail)}. Say letters, “done” or “cancel”.");
                case CommandRoute { Match: null } when confidence is float c && c < options.LowConfidence:
                    return new HintView(NoticeKind.Hint, "Didn't catch that clearly. Try again.");
            }
        }
        return null;
    }

    private void OnSpelling(SpellingRoute s, TimeSpan now, List<FeedbackCue> cues)
    {
        switch (s.Action)
        {
            case SpellingAction.Characters:
                spelling = (spelling ?? "") + s.Characters;
                break;
            case SpellingAction.Backspace:
                int n = int.TryParse(s.Characters, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) && k > 0 ? k : 1;
                if (spelling is { Length: > 0 })
                {
                    spelling = spelling[..Math.Max(0, spelling.Length - n)];
                }
                break;
            case SpellingAction.Done:
                if (spelling is { Length: > 0 })
                {
                    SetResult(new ResultView(preview ? ResultKind.Preview : ResultKind.Success, $"Spelled “{spelling}”"), now);
                    cues.Add(Cue(Earcon.None, $"Spelled {spelling}", now));
                }
                spelling = null;
                break;
            case SpellingAction.Cancel:
                spelling = null;
                SetResult(new ResultView(ResultKind.Cancelled, "Spelling cancelled"), now);
                break;
        }
    }

    private void OnModeChanged(RoutingModeChanged m, TimeSpan now, List<FeedbackCue> cues)
    {
        var before = mode;
        var beforePolicy = policy;
        bool known = modeKnown;
        mode = m.Mode;
        policy = m.Policy;
        modeKnown = true;
        if (mode == RecognitionMode.Spelling && before != RecognitionMode.Spelling)
        {
            spelling = "";
            SetHint(new HintView(NoticeKind.Info, "Spelling: say letters, NATO words (alpha, bravo…) or digits, then “done”."), now, options.HintHold);
        }
        else if (mode != RecognitionMode.Spelling)
        {
            spelling = null;
        }
        if (!known)
        {
            return;
        }
        if (mode == RecognitionMode.Sleep && before != RecognitionMode.Sleep)
        {
            cues.Add(Cue(Earcon.ListeningOff, "Sleeping. Say wake up to continue.", now));
        }
        else if (before == RecognitionMode.Sleep && mode != RecognitionMode.Sleep)
        {
            cues.Add(Cue(Earcon.ListeningOn, $"Awake. {CommandText.ModeName(mode)} mode.", now));
        }
        else if (!m.Reason.Contains("focus", StringComparison.OrdinalIgnoreCase))
        {
            // Focus-driven switches happen on every click; only announce the ones the user asked for.
            if (mode != before)
            {
                cues.Add(Cue(Earcon.None, $"{CommandText.ModeName(mode)} mode", now));
            }
            else if (policy != beforePolicy)
            {
                cues.Add(Cue(Earcon.None, policy == ModePolicy.Auto ? "Mode follows focus" : $"{CommandText.ModeName(mode)} mode, fixed", now));
            }
        }
    }

    // ---- Plans: Now / Next, results ----

    private void OnStepFinished(StepFinished sf, TimeSpan now, List<FeedbackCue> cues)
    {
        if (Step(sf.PlanId, sf.Index) is not { } step)
        {
            return;
        }
        step.Status = sf.Status;
        step.Message = sf.Message;
        if (sf.Hint is { } h)
        {
            SetHint(new HintView(NoticeKind.Hint, h), now, options.HintHold);
        }
        if (sf.Status == StepStatus.Failed)
        {
            // A phrase that is no command at all (often speech not meant for the PC) gets no error sound.
            cues.Add(IsUnknownCommand(step)
                ? Cue(Earcon.None, sf.Message ?? "Not a command", now)
                : Cue(Earcon.Error, sf.Message ?? $"{step.Info.Title} failed", now, important: true));
        }
    }

    private void OnPlanFinished(PlanFinished pf, TimeSpan now, List<FeedbackCue> cues)
    {
        if (!plans.Remove(pf.PlanId, out var plan))
        {
            return;
        }
        if (hint is { Kind: NoticeKind.Question } && hintUtterance == plan.UtteranceId)
        {
            hint = null; // answered (yes, no or stop): the plan it asked about has finished
        }
        if (Summarize(plan, pf) is not { } summary)
        {
            return;
        }
        SetResult(summary, now);
        for (var node = history.First; node is not null; node = node.Next)
        {
            if (node.Value.UtteranceId == plan.UtteranceId)
            {
                node.Value = node.Value with { Outcome = summary.Text, Kind = summary.Kind };
                break;
            }
        }
        if (summary.Kind is ResultKind.Success or ResultKind.Preview)
        {
            cues.Add(Cue(Earcon.None, summary.Kind == ResultKind.Preview ? $"Preview: {summary.Text}" : summary.Text, now));
        }
    }

    private static ResultView? Summarize(PlanState plan, PlanFinished pf)
    {
        int n = plan.Steps.Length;
        switch (pf.Outcome)
        {
            case PlanOutcome.Succeeded:
                // Plain dictation: the caption already shows the text.
                return !plan.HasCommand ? null
                    : new ResultView(ResultKind.Success, n == 1 ? plan.Steps[0].Message ?? plan.Steps[0].Info.Title : $"Done: {n} steps");
            case PlanOutcome.Previewed:
                return !plan.HasCommand ? null
                    : new ResultView(ResultKind.Preview, string.Join(" → ", plan.Steps.Select(s => s.Info.Title)));
            case PlanOutcome.Failed:
                var failed = plan.Steps.FirstOrDefault(s => s.Status == StepStatus.Failed);
                return new ResultView(failed is not null && IsUnknownCommand(failed) ? ResultKind.Info : ResultKind.Failure,
                    pf.Message ?? failed?.Message ?? "That didn't work");
            default:
                return new ResultView(ResultKind.Cancelled, pf.Message ?? "Stopped");
        }
    }

    private (StepView? Now, StepView? Next, int More) Queue()
    {
        StepView? current = null;
        StepView? next = null;
        int more = 0;
        foreach (var plan in plans.Values)
        {
            if (!plan.HasCommand)
            {
                continue; // plain dictation does not need a queue
            }
            foreach (var s in plan.Steps)
            {
                if (s.Status is not (StepStatus.Pending or StepStatus.Running))
                {
                    continue;
                }
                var view = new StepView(s.Info.Title, s.Info.Kind, s.Status, s.Info.Index + 1, plan.Steps.Length, plan.Preview);
                if (current is null)
                {
                    current = view;
                }
                else if (next is null)
                {
                    next = view;
                }
                else
                {
                    more++;
                }
            }
        }
        return (current, next, more);
    }

    private static bool IsUnknownCommand(StepState step) => step.Info is { Kind: StepKind.Command, CommandId: null };

    private StepState? Step(long planId, int index) =>
        plans.TryGetValue(planId, out var plan) && index >= 0 && index < plan.Steps.Length ? plan.Steps[index] : null;

    // ---- Helpers ----

    private void SetResult(ResultView view, TimeSpan now)
    {
        result = view;
        resultUntil = now + options.ResultHold;
    }

    private void SetHint(HintView view, TimeSpan now, TimeSpan hold)
    {
        hint = view;
        hintSince = now;
        hintUntil = now + hold;
        hintUtterance = null;
    }

    /// <summary>A cue, without repeating the same earcon within a moment ("start listening" while asleep both wakes and turns hands-free on).</summary>
    private FeedbackCue Cue(Earcon earcon, string? announcement, TimeSpan now, bool important = false)
    {
        if (earcon != Earcon.None)
        {
            if (earcon == lastEarcon && lastEarconAt is { } at && now - at < EarconRepeat)
            {
                return new FeedbackCue(Earcon.None, null);
            }
            lastEarcon = earcon;
            lastEarconAt = now;
        }
        return new FeedbackCue(earcon, announcement, important);
    }

    private static string Capitalise(string s) =>
        s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];

    private sealed class PlanState(PlanQueued queued)
    {
        public long UtteranceId { get; } = queued.UtteranceId;

        public bool Preview { get; } = queued.Preview;

        public StepState[] Steps { get; } = queued.Steps.Select(s => new StepState(s)).ToArray();

        public bool HasCommand => Steps.Any(s => s.Info.Kind != StepKind.Text);
    }

    private sealed class StepState(PlanStepInfo info)
    {
        public PlanStepInfo Info { get; } = info;

        public StepStatus Status { get; set; } = StepStatus.Pending;

        public string? Message { get; set; }
    }
}
