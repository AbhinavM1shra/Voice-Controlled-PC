using System.Globalization;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using VoicePc.Execution;
using VoicePc.Routing;
using VoicePc.Speech;
using RecognitionMode = global::VoicePc.RecognitionMode;

namespace Assistant.Voice;

/// <summary>
/// Block 11's feed for the partner's status bar: what happens on our path, as his events
/// (VoicePc.Core), so his public FeedbackModel decides what the bar shows. Three sources:
/// <list type="bullet">
/// <item>his Blocks 1-4's own events, passed through (<see cref="Speech"/>; audio left out);</item>
/// <item>Part 2's decisions for each utterance (Blocks 5-7), as his <see cref="UtteranceRouted"/>
/// (<see cref="Routed"/>);</item>
/// <item>Block 8's intents and their action.results, as one plan of one step per intent
/// (<see cref="Watch"/>). Our steps really run, so a plan is never a preview.</item>
/// </list>
/// The stream comes out of <see cref="Published"/> one event at a time, in order, on the thread
/// that produced it. In memory only: it writes and logs nothing.
/// </summary>
public sealed class BarFeed(AppClock clock)
{
    /// <summary>How long Block 9's question stays on the bar: its answer window.</summary>
    public static readonly TimeSpan QuestionHold = TimeSpan.FromSeconds(10);

    /// <summary>How long the "answer the app's dialog" hint stays, unless the user speaks first.</summary>
    public static readonly TimeSpan DialogHintHold = TimeSpan.FromSeconds(30);

    private const int RecentIds = 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<int, PlanStepInfo> _open = [];
    private readonly HashSet<int> _seen = [];
    private readonly Queue<int> _seenOrder = new();

    /// <summary>The stream for the bar. Keep handlers short: the next event waits for them.</summary>
    public event Action<SpeechEvent>? Published;

    /// <summary>Blocks 1-4: his own events, unchanged. The audio is not passed on.</summary>
    public void Speech(SpeechEvent e)
    {
        if (e is UtteranceAudio) return;
        lock (_lock) Emit(e);
    }

    /// <summary>Part 2's results for one utterance, in spoken order, as his router would have published them.</summary>
    public void Routed(SpeechResult speech, IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results)
    {
        var routes = results.Select(r => Route(clock.Mono(r.Decision.TMs), speech.UtteranceId, r.Decision, r.Intent)).ToList();
        lock (_lock) Emit(new UtteranceRouted(clock.Mono(results.Count > 0 ? results[^1].Decision.TMs : speech.TMs), speech.UtteranceId, speech.Text, routes));
    }

    /// <summary>Block 8's observers: each intent becomes a plan as it goes to Block 9, and ends with its result.</summary>
    public void Watch(IntentBus bus)
    {
        bus.IntentPublished += Started;
        bus.ResultPublished += Finished;
    }

    /// <summary>
    /// Part 2's listening mode changed (focus moved, a spoken "command mode", the bar's buttons).
    /// Part 2 decides the mode, not his router, so this stands in for his RoutingModeChanged.
    /// </summary>
    public void ModeChanged(Mode mode, bool chosen)
    {
        var shown = SpeechMapping.RecognitionModeOf(mode);
        lock (_lock)
        {
            Emit(new RoutingModeChanged(Now(), shown, chosen ? ModePolicy.Manual : ModePolicy.Auto,
                shown is RecognitionMode.Sleep or RecognitionMode.Spelling ? RecognitionMode.Command : shown, chosen ? "chosen" : "focus"));
        }
    }

    /// <summary>A warning for the bar, such as an action not run because the console is in front.</summary>
    public void Warn(int utteranceId, string text)
    {
        lock (_lock) Emit(new UserNotice(Now(), NoticeKind.Warning, text) { UtteranceId = utteranceId });
    }

    /// <summary>One routing decision, in his terms.</summary>
    public static RouteEvent Route(TimeSpan time, long utteranceId, ModeDecision decision, Intent? intent)
    {
        var mode = SpeechMapping.RecognitionModeOf(decision.Mode);
        var reason = ReasonOf(decision);
        var words = decision.NormalizedText;
        switch (intent)
        {
            case null:
                return new IgnoredRoute(time, utteranceId, words, mode,
                    decision.Mode == Mode.Sleep ? RouteReason.Sleeping : RouteReason.Empty, "nothing to act on");
            case { Kind: IntentKind.Dictation }:
                return new DictationTextRoute(time, utteranceId, Arg(intent, "text") ?? words, mode, reason);
            case { Kind: IntentKind.None } when intent.Args.ContainsKey("verbatim"):
                return new IgnoredRoute(time, utteranceId, words, mode, RouteReason.Filler, "only fillers"); // Block 7
            case { Kind: IntentKind.None }:
                return new CommandRoute(time, utteranceId, Arg(intent, "heard") ?? words, mode, reason, words, null, (float)intent.Confidence);
            default:
                var slots = intent.Args
                    .Where(a => a.Key is not ("matched_phrase" or "recovery") && a.Value?.GetValueKind() == System.Text.Json.JsonValueKind.String)
                    .ToDictionary(a => a.Key, a => a.Value!.GetValue<string>());
                var match = new CommandMatch(ContractEnum.ToWire(intent.Action), PhraseTarget.Command, Arg(intent, "matched_phrase") ?? words, slots);
                return new CommandRoute(time, utteranceId, words, mode, reason, words, match, (float)intent.Confidence);
        }
    }

    /// <summary>The bar's short wording for a step: "Open Notepad", "Click Send", "Type “hello there”".</summary>
    public static string Title(Intent intent)
    {
        if (intent.Kind == IntentKind.Dictation) return $"Type “{Shorten(Arg(intent, "text") ?? "")}”";
        var name = intent.Target?.Name ?? Capitalise(Arg(intent, "app"));
        var verb = intent.Action switch
        {
            IntentAction.OpenApp => "Open",
            IntentAction.SwitchApp => "Switch to",
            IntentAction.Invoke => "Click",
            IntentAction.Focus => "Go to",
            _ => Capitalise(ContractEnum.ToWire(intent.Action).Replace('_', ' ')),
        };
        return name is { Length: > 0 } ? $"{verb} {name}" : verb!;
    }

    private void Started(Intent intent)
    {
        if (intent.Kind == IntentKind.None) return; // nothing to run; its result may carry a hint
        var step = new PlanStepInfo(0, intent.Kind == IntentKind.Dictation ? StepKind.Text : StepKind.Command, Title(intent), ContractEnum.ToWire(intent.Action));
        lock (_lock)
        {
            if (!Remember(intent.IntentId)) return; // the same intent_id again: Block 8 drops it
            _open[intent.IntentId] = step;
            var now = Now();
            Emit(new PlanQueued(now, intent.IntentId, intent.UtteranceId, [step], Preview: false));
            Emit(new StepStarted(now, intent.IntentId, 0));
        }
    }

    private void Finished(ActionResult result)
    {
        if (result.Error == ActionErrors.DuplicateIntentId) return;
        lock (_lock)
        {
            var now = Now();
            if (!_open.TryGetValue(result.IntentId, out var step))
            {
                if (result.Say is { Key: SayKeys.HeardTypeThat } hint && hint.Args["heard"]?.GetValue<string>() is { } heard)
                {
                    Emit(new UserNotice(now, NoticeKind.Hint, $"Heard “{heard}”. Say “type that” to type it.") { UtteranceId = result.UtteranceId });
                }
                return;
            }
            if (result.Status == ActionStatus.NeedsConfirm)
            {
                Emit(new UserNotice(now, NoticeKind.Question, $"{step.Title}? Say yes or no.") { UtteranceId = result.UtteranceId, Duration = QuestionHold });
                return;
            }
            _open.Remove(result.IntentId);
            var (status, outcome, message) = result.Status switch
            {
                ActionStatus.Done or ActionStatus.Already => (StepStatus.Succeeded, PlanOutcome.Succeeded, (string?)null),
                ActionStatus.Cancelled => (StepStatus.Cancelled, PlanOutcome.Cancelled, "Stopped"),
                ActionStatus.Dropped => (StepStatus.Cancelled, PlanOutcome.Cancelled, $"Not done: {step.Title}"),
                _ when result.Error == ActionErrors.DialogWaiting => (StepStatus.Failed, PlanOutcome.Failed, $"{step.Title}: waiting for your answer"),
                _ => (StepStatus.Failed, PlanOutcome.Failed, $"{step.Title}: {Words(result.Error ?? ContractEnum.ToWire(result.Status))}"),
            };
            Emit(new StepFinished(now, result.IntentId, 0, status, message));
            Emit(new PlanFinished(now, result.IntentId, outcome, message));
            if (DialogHint(result) is { } dialogHint)
            {
                Emit(new UserNotice(now, NoticeKind.Hint, dialogHint) { UtteranceId = result.UtteranceId, Duration = DialogHintHold });
            }
        }
    }

    /// <summary>
    /// close_window opened a dialog instead of closing ("Save changes?"), or was asked to close
    /// the one it opened (Block 10 leaves it: closing it would cancel it). The app is waiting for
    /// an answer; the bar says how to give one.
    /// </summary>
    public static string? DialogHint(ActionResult result)
    {
        if (result.Say is not { Key: SayKeys.CloseDialogShown or SayKeys.CloseAnswerDialog } say) return null;
        var app = say.Args["app"]?.GetValue<string>() is { Length: > 0 } name ? name : "The app";
        const string answers = "Say “click save”, “click don't save” or “click cancel”.";
        return say.Key == SayKeys.CloseDialogShown
            ? $"{app} wants an answer before it closes. {answers}"
            : $"{app} is still waiting for an answer. {answers}";
    }

    private static RouteReason ReasonOf(ModeDecision decision) => decision.Mode switch
    {
        Mode.Dictation when decision.Checks is { KnownPhrase: true, SaidAlone: false } => RouteReason.NotIsolated,
        Mode.Dictation when decision.Checks is { KnownPhrase: true, Confident: false } => RouteReason.LowConfidence,
        Mode.Dictation => RouteReason.Dictation,
        Mode.Spelling => RouteReason.Spelling,
        Mode.Sleep => RouteReason.Sleeping,
        _ => RouteReason.CommandMode,
    };

    private bool Remember(int intentId)
    {
        if (!_seen.Add(intentId)) return false;
        _seenOrder.Enqueue(intentId);
        if (_seenOrder.Count > RecentIds) _seen.Remove(_seenOrder.Dequeue());
        return true;
    }

    private TimeSpan Now() => global::VoicePc.MonoClock.Now;

    private void Emit(SpeechEvent e)
    {
        foreach (var listener in Published?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<SpeechEvent>)listener)(e);
            }
            catch (Exception)
            {
                // The bar must not break the pipeline.
            }
        }
    }

    private static string? Arg(Intent intent, string name) =>
        intent.Args[name] is { } value && value.GetValueKind() == System.Text.Json.JsonValueKind.String ? value.GetValue<string>() : null;

    private static string Words(string code) => code.Replace('_', ' ');

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..39].TrimEnd() + "…";

    private static string? Capitalise(string? s) =>
        string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];
}
