using System.Text.Json.Nodes;
using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Assist;
using VoicePc.Speech;

namespace Assistant.Voice;

/// <summary>
/// What the feed says for our own bar, next to the partner's events (stage 6 of the new UI, 24 Dec 2026): what became of each request in the words of
/// Activity, its steps, and what his events have no place for. His bar leaves all of it out.
/// </summary>
public sealed partial class BarFeed
{
    private readonly Dictionary<int, Intent> _intents = [];
    private string _front = "";

    /// <summary>The steps of the longer request that an intent is a part of, in words; null: it is not.</summary>
    public Func<int, IReadOnlyList<string>?>? StepsOf { get; set; }

    /// <summary>Where the control is that an intent is about; null: it is about none, or that is not known.</summary>
    public Func<Intent, OnScreen?>? PlaceOf { get; set; }

    /// <summary>The camera may see a thumb now, so a question says whether that is an answer.</summary>
    public Func<string?, bool> ThumbsUpAnswers { get; set; } = _ => true;

    /// <summary>What the program is called that all this runs in, when it has a window of its own; null: it has none.</summary>
    public string? OurName { get; set; }

    private Asks? _asked;
    private bool _secret;
    private (int Utterance, Bar.LongerRequests Why)? _missed;
    private int _unclear;

    /// <summary>These words were heard too unclearly for the model: what became of them says so.</summary>
    public void Unclear(int utteranceId)
    {
        lock (_lock) _unclear = utteranceId;
    }

    private readonly Dictionary<int, NothingDone.Reason> _nothing = [];

    /// <summary>Nothing will come of this intent, for a reason that is told in place of "that's not a command". False: that is told all the same.</summary>
    internal bool Nothing(Intent intent, NothingDone.Reason reason)
    {
        lock (_lock)
        {
            // Why the model wasn't asked, or that the words themselves are in doubt, comes first.
            if (_unclear == intent.UtteranceId || _missed?.Utterance == intent.UtteranceId) return false;
            if (_nothing.Count > 20) _nothing.Clear(); // intents that never had a result
            _nothing[intent.IntentId] = reason;
            return true;
        }
    }

    private (string Words, string Why)? WhyNothing(ActionResult result) =>
        result.Say?.Key == SayKeys.HeardTypeThat && _nothing.TryGetValue(result.IntentId, out var reason) ? NothingDone.Say(reason, _secret ? "" : Text(result.Say, "heard")) : null;

    /// <summary>These words may be a longer request, and longer requests don't work now: what became of them says so.</summary>
    public void Missed(int utteranceId, Bar.LongerRequests why)
    {
        lock (_lock) _missed = (utteranceId, why);
    }

    /// <summary>Another app has the keyboard, or the same one still.</summary>
    /// <param name="secret">A password box has it.</param>
    public void Front(string app, bool secret = false)
    {
        lock (_lock)
        {
            if (app == _front && secret == _secret) return;
            (_front, _secret) = (app, secret);
            Emit(new InFront(Now(), app, secret));
        }
    }

    /// <summary>One of the facts that somebody else knows.</summary>
    public void Fact(Func<TimeSpan, BarFact> fact)
    {
        lock (_lock) Emit(fact(Now()));
    }

    /// <summary>What an utterance came to when it was no request at all.</summary>
    private void SayWhatWasHeard(int utteranceId, IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results)
    {
        if (results.Count == 0 || results.All(r => r.Intent is null && r.Decision.Mode != Mode.Sleep)) Emit(new Did(Now(), utteranceId, DidKind.NotHeard, "Didn’t catch that"));
        else if (results.Any(r => r.Intent is { Kind: IntentKind.None } none && Arg(none, "reason") == "unsure")) Emit(new Did(Now(), utteranceId, DidKind.NotTyped, "Not sure, so nothing was typed"));
        else if (results.Select(r => r.Intent).FirstOrDefault(i => i is { Kind: IntentKind.Clarify }) is { } which && Arg(which, "question") is { Length: > 0 } question) Emit(new WhichOne(Now(), utteranceId, question));
    }

    private void StepBegins(Intent intent)
    {
        _intents[intent.IntentId] = intent;
        if (PlanStep(intent) is { } step && StepsOf?.Invoke(intent.IntentId) is { Count: > 1 } titles) Emit(new Steps(Now(), intent.UtteranceId, titles, step - 1));
    }

    /// <summary>The parts of the question that his bar gets as one sentence.</summary>
    private void SayWhatItAsks(ActionResult result)
    {
        if (!_intents.TryGetValue(result.IntentId, out var intent)) return;
        var reason = Text(result.Say, "reason");
        // From the first risky step on, when the ones before it are done.
        var from = Number(result.Say, "plan_from") is { } first ? first - 1 : 0;
        IReadOnlyList<string> steps = StepsOf?.Invoke(intent.IntentId) is { Count: > 1 } all && all.Count - from > 1 ? [.. all.Skip(from)] : [];
        var typing = ActivityWords.IsTyping(intent);
        Emit(_asked = new Asks(Now(), result.UtteranceId, result.IntentId, reason switch
        {
            Assistant.Act.Safety.GateReasons.CloseWindow => AskWhy.CloseWindow,
            Assistant.Act.Safety.GateReasons.QuitHost => AskWhy.Quit,
            Assistant.Act.Safety.GateReasons.RiskyControl or Assistant.Act.Safety.GateReasons.RiskyKeys => AskWhy.Risky,
            Assistant.Act.Safety.GateReasons.NearCommand => AskWhy.DidYouMean,
            Assistant.Act.Safety.GateReasons.TypeOrDo when !NoDictation => AskWhy.DoOrType,
            Assistant.Act.Safety.GateReasons.WrittenText => AskWhy.WrittenText,
            _ => AskWhy.Unsure,
        }, ActivityWords.Asked(intent), QuestionHold)
        {
            // Asked because of its name: the whole of it, or the word it is about may be missing.
            Button = intent.Action is IntentAction.Invoke or IntentAction.ClickNumber or IntentAction.ClickPoint or IntentAction.Toggle
                ? (reason == Assistant.Act.Safety.GateReasons.RiskyControl ? intent.Target?.Name : ShownName(intent)) ?? "" : "",
            // "Close Voice control?" would be about the program, and this only closes its window.
            App = ClosesOurWindow(intent, _front) ? "" : intent.Target?.App is { Length: > 0 } app ? app : _front,
            Steps = steps,
            Heard = Arg(intent, UnderstandPipeline.NearHeardArg) ?? Arg(intent, "heard") ?? "",
            Words = typing ? WordsIn(ActivityWords.TextOf(intent)) : 0,
            NeedsVoice = !ThumbsUpAnswers(reason),
            Learns = intent.Args[UnderstandPipeline.LearnPhraseArg] is not null,
            Place = PlaceOf?.Invoke(intent),
        });
    }

    private static int? Number(SayMessage? say, string name) => say?.Args[name] is JsonValue v && v.TryGetValue<int>(out var number) ? number : null;

    private void StepEnds(ActionResult result)
    {
        if (!_intents.Remove(result.IntentId, out var intent)) return;
        var ok = result.Status is ActionStatus.Done or ActionStatus.Already;
        if (PlanStep(intent) is { } step && PlanSteps(intent) is { } of && of > 1 && ok)
        {
            // A web search does several steps of the plan in one (act.one_step_search).
            if (step + (Number(intent, SlmEscalation.TogetherArg) ?? 1) - 1 < of) return; // the next one is on its way
            Emit(new Did(Now(), result.UtteranceId, DidKind.Done, $"Did all {of} steps"));
            return;
        }
        // The user asks an app's own question, and not we.
        if (result.Say?.Key is SayKeys.CloseDialogShown or SayKeys.CloseAnswerDialog)
        {
            Emit(new AppAsks(Now(), Text(result.Say, "app")));
            Emit(new Did(Now(), result.UtteranceId, DidKind.Done, $"{Text(result.Say, "app")} asks before it closes") { IsQuiet = true });
            return;
        }
        var did = AsList(WhatItDid(Now(), intent, result, _front), intent, ok);
        // 28 Dec 2026: "Closed Voice control", and the bar was still there: only the window is gone.
        if (did is { Kind: DidKind.Done } && ClosesOurWindow(intent, Text(result.Say, "app"))) did = new Did(did.Time, did.UtteranceId, DidKind.Done, $"Closed the window. {OurName} is still on");
        if (did is not null) Emit(did);
        if (_asked?.Question != result.IntentId) return;
        // It had its yes, and the screen was another one by then.
        if (did is { Kind: DidKind.OtherWindow or DidKind.NotFound } && _asked.Button.Length > 0) Emit(new AskedInVain(Now(), result.IntentId, _asked.Button));
        else _asked = null;
    }

    private bool ClosesOurWindow(Intent intent, string app) =>
        OurName is not null && intent.Action == IntentAction.CloseWindow && !Assistant.Act.Safety.SafetyGate.IsQuitHost(intent) && app.Equals(OurName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "Start a numbered list, laptop, next item, charger": each part has a result of its own, and the last one would be "Typed 1 word". It is a list that was
    /// typed. "Scratch that" takes only the last item away, so nothing here says that it can be undone.
    /// </summary>
    private Did? AsList(Did? did, Intent intent, bool ok)
    {
        if (did is null || !ok) return did;
        switch (intent.Action)
        {
            case IntentAction.ListStart:
                _list = (intent.UtteranceId, 0);
                return did;
            case IntentAction.TypeText when _list is { } list && ActivityWords.IsTyping(intent):
                _list = (list.Began, list.Items + 1);
                // Item by item, each said on its own, is told as always; at the end it is the list.
                return list.Began == intent.UtteranceId ? new Did(did.Time, did.UtteranceId, DidKind.Done, $"Typed a list{In(_front)}") : did;
            case IntentAction.ListNext when _list is { Items: > 0 } same && same.Began == intent.UtteranceId:
                return null; // the item comes at once
            case IntentAction.ListEnd when _list is { Items: > 0 }:
                _list = null;
                return new Did(did.Time, did.UtteranceId, DidKind.Done, $"Typed a list{In(_front)}");
            case IntentAction.ListEnd:
                _list = null;
                return did;
            default:
                return did;
        }

        static string In(string app) => app.Length > 0 ? $" in {app}" : "";
    }

    /// <summary>The list that is being typed: the utterance it began with, and how many items it has.</summary>
    private (int Began, int Items)? _list;

    /// <summary>What became of a request, for our bar; null: the bar shows it in another way, or a gesture did it and the user saw it.</summary>
    /// <param name="front">The app that has the keyboard.</param>
    internal static Did? WhatItDid(TimeSpan now, Intent intent, ActionResult result, string front)
    {
        var id = (long)result.UtteranceId;
        var name = ShownName(intent) is { Length: > 0 } target ? target : Arg(intent, "app") ?? Arg(intent, "heard") ?? "";
        switch (result.Status)
        {
            case ActionStatus.Done or ActionStatus.Already:
                var quiet = intent.Action is IntentAction.ShowNumbers or IntentAction.AskUser or IntentAction.PauseListening || result.Say?.Key == SayKeys.GridZoomed
                    || intent.Action == IntentAction.SetMode && Arg(intent, "mode") is "sleep" or "listening";
                if (intent.Source is IntentSource.VisionGesture && intent.Action is IntentAction.Scroll or IntentAction.ScrollPoint or IntentAction.PressKeys or IntentAction.PointerDown or IntentAction.PointerMove or IntentAction.PointerUp) return null;
                if (intent.Action == IntentAction.Stop) return new Did(now, id, DidKind.Stopped, "Stopped");
                if (result.Say is { Key: SayKeys.SystemValue } value)
                {
                    var what = Text(value, "property");
                    return new Did(now, id, what is "volume" or "mute" ? DidKind.Volume : DidKind.Done, SettingIs(what, Text(value, "value")))
                    {
                        Why = intent.Source != IntentSource.VisionGesture ? "" : what == "mute" ? "You held up your little finger" : intent.Args["change"]?.ToString().Contains('-') == true ? "You gave a thumbs down" : "You gave a thumbs up",
                    };
                }
                if (result.Say?.Key == SayKeys.DeletedDictation) return new Did(now, id, DidKind.Done, "Took your last words away");
                var words = ActivityWords.Of([(intent, result)], front);
                if (ActivityWords.IsTyping(intent))
                {
                    var secret = result.Say?.Key == SayKeys.TypedPassword;
                    return new Did(now, id, DidKind.Typed, words) { App = front, Count = WordsIn(ActivityWords.TextOf(intent)), CanUndo = !secret && result.Status == ActionStatus.Done };
                }
                if (intent.Action is IntentAction.Invoke or IntentAction.ClickNumber or IntentAction.Toggle && intent.Target is { Name.Length: > 0, App: { Length: > 0 } app }) words += $" in {app}";
                return new Did(now, id, DidKind.Done, words) { IsQuiet = quiet };
            case ActionStatus.Dropped when result.Say?.Key == SayKeys.FailedNotCaught:
                return new Did(now, id, DidKind.NotHeard, "Didn’t catch that");
            case ActionStatus.Dropped when result.Say?.Key == SayKeys.PlanStepSkipped:
                return null; // the step before it has said why
            case ActionStatus.Dropped:
                return new Did(now, id, DidKind.Declined, NothingWas(intent));
            case ActionStatus.Cancelled:
                return new Did(now, id, DidKind.Stopped, "Stopped");
        }
        if (result.Say?.Key == SayKeys.TypedToClipboard) return new Did(now, id, DidKind.Failed, "Your words are on the clipboard") { Why = "There is no text box here. Press Ctrl+V where you want them" };
        if (WhyKept(result.Say) is { } kept) return new Did(now, id, DidKind.Failed, intent.Action == IntentAction.Undo ? "Nothing was undone" : "Nothing was deleted") { Why = kept };
        return result.Error switch
        {
            ActionErrors.TargetGone or ActionErrors.AppNotFound when name.Length > 0 => new Did(now, id, DidKind.NotFound, $"Couldn’t find “{name}”") { Name = name, Why = result.Error == ActionErrors.AppNotFound ? "No app on this PC has that name" : "" },
            ActionErrors.FocusChanged => new Did(now, id, DidKind.OtherWindow, "Stopped: a different window is in front"),
            ActionErrors.ElevatedWindow => new Did(now, id, DidKind.CantControl, "Can’t control this window"),
            _ => new Did(now, id, DidKind.Failed, ActivityWords.Of([(intent, result)], "")) { Why = Because(result) },
        };
    }

    /// <summary>What a result says for which nothing ran: the words were no command, or there was nothing to do it with.</summary>
    private void SayWhyNothingRan(ActionResult result)
    {
        switch (result.Say?.Key)
        {
            case SayKeys.HeardTypeThat:
                Emit(new Did(Now(), result.UtteranceId, DidKind.NotACommand, "That’s not a command") { Name = _secret ? "" : Text(result.Say, "heard"), CanUndo = false, Why = NoDictation ? "" : "Say “type that” to type it", Longer = _missed is { } missed && missed.Utterance == result.UtteranceId ? missed.Why : Bar.LongerRequests.Work, WasUnclear = _unclear == result.UtteranceId });
                break;
            case SayKeys.FailedNoDictation:
                Emit(new Did(Now(), result.UtteranceId, DidKind.Failed, "Nothing to take back") { Why = "Nothing was typed since the last command" });
                break;
            case SayKeys.FailedNoSuchNumber:
                Emit(new Did(Now(), result.UtteranceId, DidKind.NotFound, $"There is no number {Number(result.Say, "number")}") { Why = "Say “show numbers” to see them again" });
                break;
            case SayKeys.FailedNotSupportedYet:
                Emit(new Did(Now(), result.UtteranceId, DidKind.Failed, "It can’t do that yet") { Why = "Say “what can I say” to see what works" });
                break;
        }
    }

    /// <summary>"Volume is 50%", "Sound is off", "Dark mode is on".</summary>
    internal static string SettingIs(string property, string value) => (property, value) switch
    {
        ("mute", "on") => "Sound is off",
        ("mute", "off") => "Sound is on",
        _ => $"{Capitalise(property.Replace('_', ' '))} is {value.Replace('_', ' ')}",
    };

    private static string NothingWas(Intent intent)
    {
        var name = intent.Target?.Name ?? "";
        return Assistant.Act.Safety.SafetyGate.IsQuitHost(intent) ? $"{Arg(intent, "app")} stays on"
            : intent.Action == IntentAction.CloseWindow ? "Nothing was closed"
            : ActivityWords.IsTyping(intent) ? "Nothing was typed"
            : name.Contains("send", StringComparison.OrdinalIgnoreCase) ? "Nothing was sent"
            : name.Contains("delete", StringComparison.OrdinalIgnoreCase) || intent.Action == IntentAction.Delete ? "Nothing was deleted"
            : "Nothing was done";
    }

    /// <summary>"Scratch that" or "undo" that has taken nothing away, because it would not have been the app's own words (25 Dec 2026); null: something else.</summary>
    internal static string? WhyKept(SayMessage? say) => say?.Key switch
    {
        SayKeys.FailedNotBeforeCursor => "My last words aren’t right before the cursor any more",
        SayKeys.FailedCantReadBox => "I can’t read this box, so I don’t know which words are mine",
        SayKeys.FailedNothingToUndo => "I only undo what I did last here. Press Ctrl+Z for the rest",
        SayKeys.FailedNothingToDelete => "I have done something else since your last words",
        _ => null,
    };

    private static string Because(ActionResult result) => result switch
    {
        { Say: { Key: SayKeys.FailedCheck } check } => Capitalise(Text(check, "why"))!,
        { Error: ActionErrors.KeysHeld } => "A key was held down. Let go of it and say it again",
        { Error: ActionErrors.TerminalEnter } => "Enter in a terminal would run a command",
        { Error: ActionErrors.NotEnabled } => "It can’t be used right now",
        { Error: ActionErrors.PatternMissing or ActionErrors.UnknownAction } => "It can’t do that here",
        { Error: ActionErrors.AppDidntOpen } => "No new window has come",
        { Error: ActionErrors.NotChanged } => "Nothing has changed",
        { Error: ActionErrors.AppNotResponding } => "The app doesn’t answer",
        { Error: ActionErrors.NothingToDelete } => "What was typed last is not there any more",
        { Error: ActionErrors.NothingToFormat } => "Select the text first, then say it again",
        { Error: ActionErrors.TargetGone } => "It isn’t on the screen",
        _ => "Something went wrong",
    };

    private static int WordsIn(string? text) => (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit));

    private static int? PlanStep(Intent intent) => Number(intent, "plan_step");

    private static int? PlanSteps(Intent intent) => Number(intent, "plan_steps");

    private static int? Number(Intent intent, string name) => intent.Args[name] is JsonValue v && v.TryGetValue<int>(out var number) ? number : null;
}
