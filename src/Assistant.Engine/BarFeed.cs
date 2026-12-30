using System.Globalization;
using System.Text.Json.Nodes;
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
public sealed partial class BarFeed(AppClock clock)
{
    /// <summary>How long Block 9's question stays on the bar: its answer window.</summary>
    public static readonly TimeSpan QuestionHold = TimeSpan.FromSeconds(10);

    /// <summary>How long the "answer the app's dialog" hint stays, unless the user speaks first.</summary>
    public static readonly TimeSpan DialogHintHold = TimeSpan.FromSeconds(30);

    /// <summary>How long the time or the battery's level stays: it was asked for, to be read.</summary>
    public static readonly TimeSpan ReadingHold = TimeSpan.FromSeconds(10);

    /// <summary>A command dropped below the ask band (failed.not_caught, practice-run gap 3).</summary>
    public const string NotCaught = "Didn't catch that. Say it again.";

    /// <summary>The hint for "scratch that" with nothing to scratch (failed.no_dictation).</summary>
    public const string NothingToScratch = "Nothing to scratch: no dictation since the last command.";

    /// <summary>20 Dec 2026: dictation with the desktop or the taskbar in front (typed.to_clipboard).</summary>
    public const string OnClipboard = "No text field here, so your words are on the clipboard. Press Ctrl+V where you want them.";

    private const int RecentIds = 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<int, PlanStepInfo> _open = [];

    /// <summary>A 6b plan's whole read-back, by its first intent: the one question names every step.</summary>
    private readonly Dictionary<int, string> _readBack = [];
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
    /// <param name="told">Nothing is done, and the user has been told why: "Nothing to click here".</param>
    public void Routed(SpeechResult speech, IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results, string? told = null)
    {
        var routes = results.Select(r => Route(clock.Mono(r.Decision.TMs), speech.UtteranceId, r.Decision, r.Intent)).ToList();
        lock (_lock)
        {
            Emit(new UtteranceRouted(clock.Mono(results.Count > 0 ? results[^1].Decision.TMs : speech.TMs), speech.UtteranceId, speech.Text, routes));
            // "what can I say" (practice-run gap 1, 10 Dec): his model opens help on the route event itself,
            // as his router publishes it, not on the summary above.
            foreach (var help in routes.OfType<CommandRoute>().Where(r => r.Match?.Id == CommandIds.WhatCanISay)) Emit(help);
            if (told is null) SayWhatWasHeard(speech.UtteranceId, results);
            else Emit(new Bar.Did(Now(), speech.UtteranceId, Bar.DidKind.Failed, told.TrimEnd('.')) { IsQuiet = true });
        }
    }

    /// <summary>
    /// Nothing comes of an utterance, and there is nothing to say about it: a sound without words, somebody else's voice, or what was heard while an
    /// answer was read aloud. Without this the bar went on saying "Working on it" for six seconds (28 Dec 2026).
    /// </summary>
    public void NothingCame(int utteranceId)
    {
        // No routes: his model then takes the words away, with no hint and no line in the history.
        lock (_lock) Emit(new UtteranceRouted(Now(), utteranceId, "", []));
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
            Emit(new RoutingModeChanged(Now(), shown, chosen || !FollowsFocus ? ModePolicy.Manual : ModePolicy.Auto,
                shown is RecognitionMode.Sleep or RecognitionMode.Spelling ? RecognitionMode.Command : shown, chosen ? "chosen" : FollowsFocus ? "focus" : "default"));
        }
    }

    /// <summary>
    /// False: only the user changes the mode, and a text box doesn't (the app, without "Start by itself in a text box"). The bar then
    /// says "fixed" and not "follows focus", and a click on its mode goes from one to the other.
    /// </summary>
    public bool FollowsFocus { get; init; } = true;

    /// <summary>What <see cref="FollowsFocus"/> is for these options. The console's bar always said that it follows, and still does.</summary>
    internal static bool SaysItFollows(VoiceOptions options, Assistant.Understand.UnderstandData data) => options.Dictation is null || data.Config.Routing.ModeFollowsFocus;

    /// <summary>Nothing is typed by voice, so nothing offers it.</summary>
    public bool NoDictation { get; init; }

    /// <summary>A warning for the bar, such as an action not run because the console is in front.</summary>
    public void Warn(int utteranceId, string text)
    {
        lock (_lock) Emit(new UserNotice(Now(), NoticeKind.Warning, text) { UtteranceId = utteranceId });
    }

    /// <summary>17 Dec 2026: the question for <paramref name="utteranceId"/> is asked again, with its whole time (an unclear yes).</summary>
    public void AskAgain(int utteranceId, string text)
    {
        lock (_lock)
        {
            Emit(new UserNotice(Now(), NoticeKind.Question, text) { UtteranceId = utteranceId, Duration = QuestionHold });
            if (_asked is { } asked && asked.UtteranceId == utteranceId) Emit(_asked = asked with { Time = Now(), WasUnclear = true });
        }
    }

    /// <summary>A notice for the bar: information (a plan read back) or a warning (a step that stopped a plan).</summary>
    /// <param name="hold">How long it stays; null: the bar's default.</param>
    public void Notice(int utteranceId, string text, bool warning = false, TimeSpan? hold = null)
    {
        lock (_lock) Emit(new UserNotice(Now(), warning ? NoticeKind.Warning : NoticeKind.Info, text) { UtteranceId = utteranceId, Duration = hold });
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
            case { Kind: IntentKind.None } when Arg(intent, "reason") == Assistant.Understand.UnderstandPipeline.ReasonListStopped:
                return new IgnoredRoute(time, utteranceId, words, mode, RouteReason.CommandChain, "stopped here: the window changed, so say the rest again"); // 14 Dec
            case { Kind: IntentKind.None } when Arg(intent, "reason") == "unsure":
                return new IgnoredRoute(time, utteranceId, words, mode, RouteReason.LowConfidence, "not sure what was said: say \"type that\" to type it"); // 14 Dec
            case { Kind: IntentKind.None } when Arg(intent, "reason") == "noise":
                return new IgnoredRoute(time, utteranceId, words, mode, RouteReason.LowConfidence, "too faint to type"); // gap 4, 10 Dec
            case { Kind: IntentKind.None } when intent.Args.ContainsKey("verbatim"):
                return new IgnoredRoute(time, utteranceId, words, mode, RouteReason.Filler, "only fillers"); // Block 7
            case { Kind: IntentKind.None } when Arg(intent, "v2_action") == "show_help":
                // "what can I say" (practice-run gap 1, 10 Dec): his bar opens its help panel for this id.
                return new CommandRoute(time, utteranceId, words, mode, reason, words,
                    new CommandMatch(CommandIds.WhatCanISay, PhraseTarget.Command, Arg(intent, "matched_phrase") ?? words, new Dictionary<string, string>()), (float)intent.Confidence);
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

    /// <summary>
    /// The words for the say keys added on 10 Dec (practice-run gaps 1 and 3), for the bar and the
    /// console: "Not supported yet: volume up.", "Showing what you can say.", "Didn't catch that.
    /// Say it again." Null for any other key.
    /// </summary>
    public static string? Notice(SayMessage? say) => say?.Key switch
    {
        SayKeys.FailedNotSupportedYet => say.Args["action"] is JsonValue a && a.TryGetValue<string>(out var action) && action.Length > 0
            ? $"Not supported yet: {action.Replace('_', ' ')}."
            : "Not supported yet.",
        SayKeys.HelpShown => "Showing what you can say.",
        SayKeys.FailedNotCaught => NotCaught,
        // Phase 4 (11 Dec 2026): a step whose after-check failed, and how a 6b plan ended.
        SayKeys.FailedCheck => $"Couldn't {Words(Text(say, "action"))} {Text(say, "name")}: {Text(say, "why")}.",
        SayKeys.PlanDone => say.Args["unchanged"] is JsonValue u && u.TryGetValue<bool>(out var unchanged) && unchanged ? LastClickChangedNothing : "Done.",
        // Vision lane (18 Dec 2026): "what is this".
        SayKeys.PointerDescribe => $"That is the {Text(say, "name")} {Text(say, "kind")}.",
        SayKeys.PlanStopped => $"Couldn't finish: step {Text(say, "step")} of {Text(say, "of")}, {Text(say, "what")}: {Text(say, "why")}.",
        _ => null,
    };

    /// <summary>23 Dec 2026: a plan that ended on a click that did nothing anyone could see does not say a bare "Done."</summary>
    public const string LastClickChangedNothing = "All steps ran, but no change was seen after the last click.";

    /// <summary>23 Dec 2026: the same for one click asked for by name or number.</summary>
    public static string ClickChangedNothing(string? name) => $"Clicked {(string.IsNullOrWhiteSpace(name) ? "it" : Shorten(name))}, but no change was seen on the screen.";

    /// <summary>23 Dec 2026 (act.pause_plans): "pause" was heard while a step runs.</summary>
    public const string Pausing = "Pausing after this step.";

    // "Paused" alone is what our bar says when it doesn't listen ("Say “wake up”"), so these say what is paused.

    /// <summary>The plan is held.</summary>
    public const string Paused = "Your request is paused. Say “continue” to carry on.";

    /// <summary>The user took the mouse or keyboard while a plan ran.</summary>
    public const string PausedByYou = "Your request is paused: you took control. Say “continue” to carry on.";

    /// <summary>
    /// 28 Dec 2026: a single action, or words still being worked out, that the user stopped by taking over. It read
    /// "Paused: you took control.", though nothing was left to go on with. Should the words turn out to be a plan,
    /// that is held and <see cref="PausedByYou"/> follows.
    /// </summary>
    /// <param name="what">What <see cref="TakeoverWatch.TookOver"/> says the user did.</param>
    public static string StoppedByYou(string what) => $"Stopped, because you {what switch
    {
        "mouse moved" => "moved the mouse",
        "mouse clicked" => "clicked",
        "mouse wheel turned" => "scrolled",
        _ => "pressed a key",
    }}. Say it again if you still want it.";

    /// <summary>The plan is held, and more was said after it in the same breath: that is not kept.</summary>
    public const string PausedRestNotDone = "Your request is paused. Say “continue” to carry on. What you said after it was not done.";

    /// <summary>"continue" was heard.</summary>
    public static string GoingOn(int step, int of) => $"Carrying on at step {step} of {of}.";

    /// <summary>What a web search in one step types is an address, and no words to search for.</summary>
    internal static bool IsAddress(string web) => web.Contains('.') && !web.Contains(' ');

    /// <summary>29 Dec 2026: the window is there, and what the plan opened it for is not yet.</summary>
    public static string StillOpening(string? app) => $"Waiting for {(string.IsNullOrWhiteSpace(app) ? "the window" : Shorten(app))} to finish opening.";

    /// <summary>The bar's short wording for a step: "Open Notepad", "Click Send", "Type “hello there”".</summary>
    public static string Title(Intent intent)
    {
        if (intent.Kind == IntentKind.Dictation || intent.Action == IntentAction.TypeText) return $"Type “{Shorten(Arg(intent, "text") ?? "")}”";
        if (Assistant.Act.Safety.SafetyGate.IsQuitHost(intent)) return $"Quit {Arg(intent, "app")}";
        if (Assistant.Act.Safety.SafetyGate.HostSwitch(intent) is { } turns) return CameraWords.Title(turns);
        if (FormatOrListTitle(intent) is { } own) return own; // their target is just the focused field
        if (Arg(intent, "says") is { Length: > 0 } says) return Capitalise(says)!; // 28 Dec 2026: "Search YouTube for “cat videos”", "Go to the next tab"
        if (intent.Action == IntentAction.Open && Arg(intent, "web") is { } web)
        {
            // act.one_step_search (23 Dec 2026): "Search “weather in pune”", "Go to github.com".
            return IsAddress(web) ? $"Go to {Shorten(web)}" : $"Search “{Shorten(web)}”";
        }
        var name = ShownName(intent) ?? Capitalise(Arg(intent, "app"));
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

    /// <summary>The control's name as shown: a long one by its title (28 Dec 2026).</summary>
    internal static string? ShownName(Intent intent) => intent.Target?.Name is not { } name ? null
        : intent.Action is IntentAction.Invoke or IntentAction.Toggle or IntentAction.Focus or IntentAction.ClickNumber or IntentAction.ClickPoint or IntentAction.Expand or IntentAction.Collapse or IntentAction.ScrollTo or IntentAction.SetValue ? Assistant.Understand.Commands.ControlNames.Short(name) : name;

    /// <summary>
    /// format and the list actions (review issue 4): "Bold that", "Italics on", "Heading 2",
    /// "Normal text", "Start numbered list", "Next item", "End list", "Indent", "Outdent". Since issue 5:
    /// "Press Ctrl+S", "Click 5 (Send)", "Show numbers", "Hide numbers".
    /// </summary>
    private static string? FormatOrListTitle(Intent intent)
    {
        switch (intent.Action)
        {
            case IntentAction.Format:
            {
                var style = Arg(intent, "style");
                var scope = Arg(intent, "scope");
                if (style is "heading_1" or "heading_2" or "heading_3") return $"Heading {style[^1]}";
                if (style == "normal") return "Normal text";
                if (style is "bigger" or "smaller") return style == "bigger" ? "Bigger letters" : "Smaller letters";
                var word = style switch { "bold" => "Bold", "italic" => scope is "on" or "off" ? "Italics" : "Italicize", "underline" => "Underline", _ => "Format" };
                return scope switch { "on" => $"{word} on", "off" => $"{word} off", "that" => $"{word} that", _ => word };
            }
            case IntentAction.ListStart:
                return Arg(intent, "list_type") == "numbered" ? "Start numbered list" : "Start bulleted list";
            case IntentAction.ListNext:
                return "Next item";
            case IntentAction.ListEnd:
                return "End list";
            case IntentAction.Indent:
                return "Indent";
            case IntentAction.Outdent:
                return "Outdent";
            // Priority commands (2026-12-09, review issue 5)
            case IntentAction.PressKeys when intent.Args["keys"] is System.Text.Json.Nodes.JsonArray keys:
                return $"Press {KeyWireNames.Display(keys.Select(k => k?.GetValue<string>() ?? ""))}";
            case IntentAction.ClickNumber when intent.Args["grid"] is not null:
            {
                var cell = intent.Args["number"]?.ToJsonString() ?? "";
                return intent.Args["zoom"]?.GetValueKind() == System.Text.Json.JsonValueKind.True ? $"Grid {cell}" : $"Click grid {cell}";
            }
            case IntentAction.ClickNumber when intent.Args["point"] is not null:
                return $"Click {Arg(intent, "name") ?? "that spot"}"; // vision, Week 2: a point the model chose
            case IntentAction.ClickNumber:
            {
                var number = intent.Args["number"]?.ToJsonString() ?? "";
                return ShownName(intent) is { Length: > 0 } clicked ? $"Click {number} ({clicked})" : $"Click {number}";
            }
            case IntentAction.ShowNumbers:
                return Arg(intent, "state") == "off" ? "Hide numbers" : Arg(intent, "style") == "grid" ? "Show grid" : "Show numbers";
            default:
                return null;
        }
    }

    private readonly HashSet<int> _fixes = [];

    private void Started(Intent intent)
    {
        if (intent.Kind == IntentKind.None) return; // nothing to run; its result may carry a hint
        // A word changed on the program's own panel: the bar says that in its own way (WordFixed).
        if (intent.Args[Assistant.Act.Handlers.TypeTextHandler.FixesArg] is not null)
        {
            lock (_lock) _fixes.Add(intent.IntentId);
            return;
        }
        var step = new PlanStepInfo(0, intent.Kind == IntentKind.Dictation ? StepKind.Text : StepKind.Command, Title(intent), ContractEnum.ToWire(intent.Action));
        lock (_lock)
        {
            if (!Remember(intent.IntentId)) return; // the same intent_id again: Block 8 drops it
            _open[intent.IntentId] = step;
            if (intent.Args["plan_readback"] is JsonValue rb && rb.TryGetValue<string>(out var readBack) && readBack.Length > 0) _readBack[intent.IntentId] = readBack;
            var now = Now();
            Emit(new PlanQueued(now, intent.IntentId, intent.UtteranceId, [step], Preview: false));
            Emit(new StepStarted(now, intent.IntentId, 0));
            StepBegins(intent);
        }
    }

    private void Finished(ActionResult result)
    {
        if (result.Error == ActionErrors.DuplicateIntentId) return;
        lock (_lock)
        {
            if (_fixes.Remove(result.IntentId)) return;
            var now = Now();
            if (!_open.TryGetValue(result.IntentId, out var step))
            {
                if (WhyNothing(result) is var (words, why))
                {
                    _nothing.Remove(result.IntentId);
                    Emit(new UserNotice(now, NoticeKind.Warning, $"{words}. {why}.") { UtteranceId = result.UtteranceId });
                    Emit(new Bar.Did(now, result.UtteranceId, Bar.DidKind.NothingDone, words) { Why = why });
                    return;
                }
                if (result.Say is { Key: SayKeys.HeardTypeThat } hint && hint.Args["heard"]?.GetValue<string>() is { } heard)
                {
                    Emit(new UserNotice(now, NoticeKind.Hint, _secret ? "That’s not a command." : NoDictation ? $"Heard “{heard}”. That’s not a command." : $"Heard “{heard}”. Say “type that” to type it.") { UtteranceId = result.UtteranceId });
                }
                else if (result.Say?.Key is SayKeys.FailedNoDictation)
                {
                    Emit(new UserNotice(now, NoticeKind.Hint, NothingToScratch) { UtteranceId = result.UtteranceId }); // review issue 6
                }
                else if (result.Say?.Key is SayKeys.FailedNotSupportedYet)
                {
                    Emit(new UserNotice(now, NoticeKind.Info, Notice(result.Say)!) { UtteranceId = result.UtteranceId }); // gap 1, 10 Dec
                }
                SayWhyNothingRan(result);
                return;
            }
            if (result.Status == ActionStatus.NeedsConfirm)
            {
                // Issue 7: a 6b plan asks once, on its first step; the later steps only wait for that answer.
                if (result.Say?.Key == SayKeys.ConfirmPlanStep) return;
                // Phase 4: Block 5 was unsure the words in a text field were a command.
                var typeIt = result.Say?.Args["reason"] is JsonValue why && why.TryGetValue<string>(out var w) && w == "type_or_do" && !NoDictation
                    ? " Or say \"type that\" to type it." : "";
                if (_readBack.Remove(result.IntentId, out var whole))
                {
                    Emit(new UserNotice(now, NoticeKind.Question, $"{whole}? Say yes or no.{typeIt}") { UtteranceId = result.UtteranceId, Duration = QuestionHold });
                    SayWhatItAsks(result);
                    return;
                }
                var more = result.Say?.Args["plan_steps"] is JsonValue steps && steps.TryGetValue<int>(out var n) && n > 1
                    ? $", then {n - 1} more step{(n == 2 ? "" : "s")}" : "";
                var goesOff = result.Say?.Args["reason"] is JsonValue quits && quits.TryGetValue<string>(out var q) && q == Assistant.Act.Safety.GateReasons.QuitHost
                    ? " The microphone and camera go off." : "";
                Emit(new UserNotice(now, NoticeKind.Question, $"{step.Title}{more}?{goesOff} Say yes or no.{typeIt}") { UtteranceId = result.UtteranceId, Duration = QuestionHold });
                SayWhatItAsks(result);
                return;
            }
            _open.Remove(result.IntentId);
            _readBack.Remove(result.IntentId);
            var (status, outcome, message) = result.Status switch
            {
                // A command heard below the ask band (practice-run gap 3, 10 Dec): failed, so the error earcon plays.
                ActionStatus.Dropped when result.Say?.Key == SayKeys.FailedNotCaught => (StepStatus.Failed, PlanOutcome.Failed, NotCaught),
                ActionStatus.Done or ActionStatus.Already => (StepStatus.Succeeded, PlanOutcome.Succeeded, (string?)null),
                ActionStatus.Cancelled => (StepStatus.Cancelled, PlanOutcome.Cancelled, "Stopped"),
                ActionStatus.Dropped => (StepStatus.Cancelled, PlanOutcome.Cancelled, $"Not done: {step.Title}"),
                _ when WhyKept(result.Say) is { } kept => (StepStatus.Failed, PlanOutcome.Failed, $"{(result.Action == IntentAction.Undo ? "Nothing was undone" : "Nothing was deleted")}. {kept}"),
                _ when result.Say?.Key == SayKeys.TypedToClipboard => (StepStatus.Failed, PlanOutcome.Failed, OnClipboard),
                _ when result.Error == ActionErrors.DialogWaiting => (StepStatus.Failed, PlanOutcome.Failed, $"{step.Title}: waiting for your answer"),
                _ when result.Say?.Key == SayKeys.FailedCheck => (StepStatus.Failed, PlanOutcome.Failed, $"{step.Title}: {Text(result.Say, "why")}"),
                _ => (StepStatus.Failed, PlanOutcome.Failed, $"{step.Title}: {Words(result.Error ?? ContractEnum.ToWire(result.Status))}"),
            };
            Emit(new StepFinished(now, result.IntentId, 0, status, message));
            Emit(new PlanFinished(now, result.IntentId, outcome, message));
            if (DialogHint(result) is { } dialogHint)
            {
                Emit(new UserNotice(now, NoticeKind.Hint, dialogHint) { UtteranceId = result.UtteranceId, Duration = DialogHintHold });
            }
            if (Reading(result) is { } reading)
            {
                Emit(new UserNotice(now, NoticeKind.Info, reading) { UtteranceId = result.UtteranceId, Duration = result.Action == IntentAction.SystemGet ? ReadingHold : null });
            }
            if (OverlayHint(result) is { } overlayHint)
            {
                Emit(new UserNotice(now, NoticeKind.Hint, overlayHint) { UtteranceId = result.UtteranceId, Duration = DialogHintHold });
            }
            StepEnds(result);
        }
    }

    /// <summary>
    /// 29 Dec 2026: what was read or set, in words: "The volume is 60%.", "The battery is at 73%, charging.", "It is 7:42 AM." Until then
    /// the bar said that the volume was read, and not what it was. Null for any other result.
    /// </summary>
    public static string? Reading(ActionResult result)
    {
        if (result.Status is not (ActionStatus.Done or ActionStatus.Already) || result.Say is not { Key: SayKeys.SystemValue } say || Text(say, "value") is not { Length: > 0 } value) return null;
        return Text(say, "property") switch
        {
            "mute" => value == "on" ? "The sound is off." : "The sound is on.",
            "dark_mode" => $"Dark mode is {value}.",
            "battery" => value.Contains('%') ? $"The battery is at {value}." : $"The battery is {value}.",
            "time" or "date" => $"It is {value}.",
            "volume" or "brightness" => $"The {Text(say, "property")} is {value}.",
            _ => null,
        };
    }

    /// <summary>
    /// Week 4: what to say next once numbers or the grid are on the screen, or the grid has zoomed.
    /// Null for any other result.
    /// </summary>
    public static string? OverlayHint(ActionResult result) => result.Status != ActionStatus.Done ? null : result.Say?.Key switch
    {
        SayKeys.NumbersShown => "Say a number to click it. Say “hide numbers” to take them away.",
        SayKeys.GridShown => "Say a number to zoom into that square, or “click” and a number to click it.",
        SayKeys.GridZoomed => "Say a number to zoom again, or “click” and a number to click there. “Hide grid” to cancel.",
        _ => null,
    };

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

    /// <summary>A say arg as text ("" when missing).</summary>
    private static string Text(SayMessage? say, string name) => say?.Args[name] switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString(),
        _ => "",
    };

    internal static string Shorten(string text) => text.Length <= 40 ? text : text[..39].TrimEnd() + "…";

    private static string? Capitalise(string? s) =>
        string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];
}
