using System.Text.Json.Nodes;
using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Understand;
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

    /// <summary>Another app has the keyboard, or the same one still.</summary>
    public void Front(string app)
    {
        lock (_lock)
        {
            if (app == _front) return;
            _front = app;
            Emit(new InFront(Now(), app));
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

    private void StepEnds(ActionResult result)
    {
        if (!_intents.Remove(result.IntentId, out var intent)) return;
        var ok = result.Status is ActionStatus.Done or ActionStatus.Already;
        if (PlanStep(intent) is { } step && PlanSteps(intent) is { } of && of > 1 && ok)
        {
            if (step < of) return; // the next one is on its way
            Emit(new Did(Now(), result.UtteranceId, DidKind.Done, $"Did all {of} steps"));
            return;
        }
        // The user asks an app's own question, and not we.
        if (result.Say?.Key is SayKeys.CloseDialogShown or SayKeys.CloseAnswerDialog)
        {
            Emit(new AppAsks(Now(), Text(result.Say, "app")));
            return;
        }
        if (WhatItDid(Now(), intent, result, _front) is { } did) Emit(did);
    }

    /// <summary>What became of a request, for our bar; null: the bar shows it in another way, or a gesture did it and the user saw it.</summary>
    /// <param name="front">The app that has the keyboard.</param>
    internal static Did? WhatItDid(TimeSpan now, Intent intent, ActionResult result, string front)
    {
        var id = (long)result.UtteranceId;
        var name = intent.Target?.Name is { Length: > 0 } target ? target : Arg(intent, "app") ?? Arg(intent, "heard") ?? "";
        switch (result.Status)
        {
            case ActionStatus.Done or ActionStatus.Already:
                if (intent.Action is IntentAction.ShowNumbers or IntentAction.AskUser or IntentAction.PauseListening || result.Say?.Key == SayKeys.GridZoomed) return null;
                if (intent.Action == IntentAction.SetMode && Arg(intent, "mode") is "sleep" or "listening") return null;
                if (intent.Source is IntentSource.VisionGesture && intent.Action is IntentAction.Scroll or IntentAction.ScrollPoint or IntentAction.PressKeys or IntentAction.PointerDown or IntentAction.PointerMove or IntentAction.PointerUp) return null;
                if (intent.Action == IntentAction.Stop) return new Did(now, id, DidKind.Stopped, "Stopped");
                if (result.Say is { Key: SayKeys.SystemValue } value)
                {
                    var what = Text(value, "property");
                    return new Did(now, id, what is "volume" or "mute" ? DidKind.Volume : DidKind.Done, SettingIs(what, Text(value, "value")))
                    {
                        Why = intent.Source != IntentSource.VisionGesture ? "" : what == "mute" ? "You held up your little finger" : "You showed your thumb",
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
                return new Did(now, id, DidKind.Done, words);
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
                Emit(new Did(Now(), result.UtteranceId, DidKind.NotACommand, "That’s not a command") { Name = Text(result.Say, "heard"), CanUndo = false, Why = NoDictation ? "" : "Say “type that” to type it" });
                break;
            case SayKeys.FailedNoDictation:
                Emit(new Did(Now(), result.UtteranceId, DidKind.Failed, "Nothing to take back") { Why = "Nothing was typed since the last command" });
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
        return intent.Action == IntentAction.CloseWindow ? "Nothing was closed"
            : ActivityWords.IsTyping(intent) ? "Nothing was typed"
            : name.Contains("send", StringComparison.OrdinalIgnoreCase) ? "Nothing was sent"
            : name.Contains("delete", StringComparison.OrdinalIgnoreCase) || intent.Action == IntentAction.Delete ? "Nothing was deleted"
            : "Nothing was done";
    }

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
        { Error: ActionErrors.NothingToFormat } => "Nothing was typed just before",
        { Error: ActionErrors.TargetGone } => "It isn’t on the screen",
        _ => "Something went wrong",
    };

    private static int WordsIn(string? text) => (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit));

    private static int? PlanStep(Intent intent) => Number(intent, "plan_step");

    private static int? PlanSteps(Intent intent) => Number(intent, "plan_steps");

    private static int? Number(Intent intent, string name) => intent.Args[name] is JsonValue v && v.TryGetValue<int>(out var number) ? number : null;
}
