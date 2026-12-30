using System.Globalization;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Routing;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>
/// Block 6: turn a matched command phrase into an intent. Resolves the &lt;control&gt; slot
/// against the screen; confidence = command confidence (speech confidence without glue words,
/// <see cref="RouteResult.CommandConfidence"/>) x match score.
/// </summary>
public sealed class CommandEngine(UnderstandConfig config, IControlMatcher matcher, ListStateMachine lists)
{
    private readonly Thresholds _t = config.Thresholds;

    public Intent Build(RouteResult route, SpeechResult speech, ScreenSnapshot screen, PipelineState state, int intentId, IClock clock)
    {
        if (route.Match is not { } match || !route.AllPass) return NotACommand(route, speech, screen, intentId, clock);
        var command = match.Command;
        var span = Timing.Span(speech, route.Body.Skip(match.Start).Take(match.End - match.Start).Select(t => t.WordIndex));
        if (command.V2Action is { } wanted) return NeedsV2(route, match, wanted, speech, screen, intentId, clock, span);

        var kind = IntentKind.Command;
        var action = command.Action;
        IntentTarget? target;
        var args = (JsonObject)command.Args.DeepClone();
        var matchScore = 1.0;
        // 15 Dec 2026: glue words, polite words and fillers do not lower it (ModeRouter.CommandConfidence).
        // With stammer fragments merged away the intent still carries Part 1's confidence (example C);
        // the mean of the words left only decides the routing.
        var heard = route.Normalized.DroppedStammer ? speech.Confidence : route.CommandConfidence;
        // The words are a command phrase as said, slot included: Block 9's exact-phrase bands.
        var exactSlot = match.Pattern.Slot is null or SlotKind.This;
        var slot = match.Pattern.Slot;
        var slotText = match.SlotText;
        if (NumberAsName(match, screen) is { } called)
        {
            if (command.Id == BareNumber && !screen.Controls.Any(c => c.Enabled && LevenshteinControlMatcher.Prepare(c.Name) == called)) return NoSuchNumber(int.Parse(called, CultureInfo.InvariantCulture), false);
            (action, slot, slotText) = (IntentAction.Invoke, SlotKind.Control, called);
        }

        switch (slot)
        {
            case SlotKind.Control:
            {
                var goesTo = GoesTo(match);
                var ranked = matcher.RankSpoken(slotText, Named(screen, goesTo));
                var candidates = Meant(ranked);
                // Two plausible controls: ask, don't guess (example E).
                if (candidates.Count >= 2 && Score.AtMost(candidates[0].Score - candidates[1].Score, _t.ClarifyWithin)) return WhichOne(Choices(candidates));
                if (ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, _t.ControlAccept))
                {
                    var best = ranked.Count == 0 ? null : ranked[0];
                    // Same shape as NotACommand (heard, matched_phrase, reason) plus what was looked for.
                    var none = new JsonObject
                    {
                        ["heard"] = string.Join(' ', route.Body.Select(t => t.Text)),
                        ["matched_phrase"] = match.Pattern.Text,
                        ["reason"] = "no_control_match",
                        ["control_query"] = slotText,
                        ["best_match"] = best is null ? null : IntentArgs.From(new ClarifyOption(best.Control.Id, best.Control.Name, best.Score)),
                    };
                    return Make(speech, screen, intentId, clock, IntentKind.None, IntentAction.None, null, none, heard, span);
                }
                matchScore = ranked[0].Score;
                exactSlot = Score.AtLeast(matchScore, 1.0);
                target = Targets.Of(ranked[0].Control, screen);
                // "click Bold" on a toggle button is a toggle (flip), which Block 10 can check (review issue 6).
                var flips = ranked[0].Control.Patterns.Contains(ControlPattern.Toggle);
                if (action == IntentAction.Invoke && flips) action = IntentAction.Toggle;
                if (command.Action == IntentAction.Toggle)
                {
                    // 28 Dec 2026: "check the weather" on a link is a click; it failed, as a link cannot be toggled.
                    if (!flips) action = IntentAction.Invoke;
                    else if (match.Pattern.Prefix[0] is "check" or "tick") args["state"] = "on";
                    else if (match.Pattern.Prefix[0] is "uncheck" or "untick") args["state"] = "off";
                }
                if (goesTo && IsPressed(ranked[0].Control)) action = IntentAction.Invoke;
                args["matched_phrase"] = match.Pattern.Text;
                args["match_score"] = matchScore;
                // Week 4: a control read off the screen (ocr, uia_ocr) says so, for the field report
                // that tunes the source factors. UI Automation's own controls carry no source.
                if (ranked[0].Control.Source is { Length: > 0 } source) args[ControlSourceArg] = source;
                break;
            }
            case SlotKind.This:
                target = Targets.FocusedWindow(screen);
                args["matched_phrase"] = match.Pattern.Text;
                args["match_score"] = matchScore;
                break;
            case SlotKind.App:
                target = null;
                args["matched_phrase"] = match.Pattern.Text;
                args["app"] = match.SoundsLikeApp ?? match.SlotText;
                exactSlot = match.SoundsLikeApp is null;
                // "open vs code" -> Visual Studio Code (app_aliases, practice-run gap 6, 10 Dec).
                if (config.AppAliases.TryGetValue(TextNorm.Simplify(args["app"]!.GetValue<string>()), out var aliased)) args["app"] = aliased;
                if (match.SoundsLikeApp is not null)
                {
                    // "open nodepad": the app the words sound like, scored so that Block 9 asks first.
                    args["heard_app"] = match.SlotText;
                    matchScore = match.SlotScore;
                    args["match_score"] = matchScore;
                }
                break;
            case SlotKind.Window:
            {
                var titled = WindowTitles.For(match.Pattern, slotText, screen)!;
                if (titled.Tabs.Count > 1) return WhichOne([.. titled.Tabs.Select(t => new ControlScore(t, match.SlotScore))]);
                target = null;
                matchScore = match.SlotScore;
                exactSlot = titled.Exact;
                args["matched_phrase"] = match.Pattern.Text;
                args["match_score"] = matchScore;
                if (!exactSlot) args["heard_app"] = slotText; // as for an app the words only sound like: Block 9 asks
                if (titled.Window is not { } window)
                {
                    (action, target) = (IntentAction.Invoke, Targets.Of(titled.Tabs[0], screen));
                    break;
                }
                args["app"] = window.App;
                args[OpenWindow.Arg] = window.Title;
                args[SlmEscalation.SaysArg] = $"switch to “{window.Title}”";
                break;
            }
            case SlotKind.Number:
                target = TargetOf(command, screen);
                args["matched_phrase"] = match.Pattern.Text;
                args["amount"] = NumberWords.TryParseAfter(match.SlotTokens.Select(t => t.Text).ToList(), match.Pattern.Prefix.Count > 0);
                if (action == IntentAction.ClickNumber)
                {
                    // "click 5" (2026-12-09, review issue 5): the number is control c5 of this
                    // snapshot, the number a numbers overlay shows on it.
                    var number = args["amount"]!.GetValue<int>();
                    args["number"] = number;
                    if (screen.GridShown == true)
                    {
                        // Week 3: the mouse grid is up, so the number is one of its cells. A bare
                        // number zooms in; "click N" clicks the cell's centre. No control target.
                        if (number is < 1 or > 9) return NoSuchNumber(number);
                        args["grid"] = true;
                        args["zoom"] = command.Id == "number_short";
                        target = null;
                        exactSlot = true;
                        break;
                    }
                    var numbered = screen.Controls.FirstOrDefault(c => c.Id == $"c{number}");
                    if (numbered is null) return NoSuchNumber(number);
                    target = Targets.Of(numbered, screen);
                    // 16 Dec 2026 (Week 1 logs): the number is one of the few on screen, a closed set,
                    // yet Parakeet scores number words low ("click fourteen" 0.32-0.58), so every
                    // other "click N" in Calculator was dropped. A number that is on screen takes
                    // Block 9's exact-phrase bands: runs from 0.50, asks from 0.30. Risky names still ask.
                    exactSlot = true;
                }
                break;
            case SlotKind.Keys:
                target = null;
                args["matched_phrase"] = match.Pattern.Text;
                args["keys"] = new JsonArray([.. KeyNames.Parse(match.SlotTokens.Select(t => t.Text).ToList())!.Select(k => JsonValue.Create(k))]);
                break;
            default:
                target = TargetOf(command, screen);
                break;
        }

        if (ListStateMachine.Handles(action))
        {
            args = lists.Apply(action, args, screen, state);
        }
        var exact = route.ExactPhrase && exactSlot;
        if (exact) args[ExactPhraseArg] = true;
        var confidence = Score.Round(heard * matchScore);
        // 28 Dec 2026: also when only the name matched loosely took it below the bar ("click sand" for Send).
        if (route.AskFirst || route.CommandListening && (speech.Activation == Activation.PushToTalk || Score.AtLeast(heard, _t.Confident))
            && !Score.AtLeast(confidence, exact ? _t.ExactCommandConfident : _t.Confident))
            args[AskFirstArg] = true;

        return Make(speech, screen, intentId, clock, kind, action, target, args, confidence, span);

        Intent WhichOne(IReadOnlyList<ControlScore> choices)
        {
            var options = choices.Select(c => new ClarifyOption(c.Control.Id, c.Control.Name, c.Score)).ToList();
            var names = options.Select(o => o.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var question = names.Count > 1 ? $"{names[0]}, or {names[1]}?" : $"Which {names[0]}? There are {options.Count}: say a number.";
            return Make(speech, screen, intentId, clock, IntentKind.Clarify, IntentAction.AskUser, null, IntentArgs.From(new ClarifyArgs(question, options)), heard, span);
        }

        Intent NoSuchNumber(int number, bool? shown = null)
        {
            var none = new JsonObject
            {
                ["heard"] = string.Join(' ', route.Body.Select(t => t.Text)),
                ["matched_phrase"] = match.Pattern.Text,
                ["reason"] = ReasonNoSuchNumber,
                ["number"] = number,
            };
            if (shown is { } s) none[NumbersShownArg] = s;
            return Make(speech, screen, intentId, clock, IntentKind.None, IntentAction.None, null, none, heard, span);
        }
    }

    /// <summary>
    /// 28 Dec 2026: "click nine" while neither the numbers nor the grid are on the screen names a control ("Nine" in
    /// Calculator); it used to click the ninth control of a list that nobody sees. The name, as digits; null when
    /// the number is one the user sees, or the snapshot does not say.
    /// </summary>
    private static string? NumberAsName(PhraseMatch match, ScreenSnapshot screen) =>
        match.Command.Action == IntentAction.ClickNumber && screen is { NumbersShown: false } and not { GridShown: true }
        && NumberWords.TryParseAfter([.. match.SlotTokens.Select(t => t.Text)], match.Pattern.Prefix.Count > 0) is { } number
            ? number.ToString(CultureInfo.InvariantCulture)
            : null;

    /// <summary>The command of a number said by itself ("nine"): without numbers on the screen, only a control of exactly that name.</summary>
    private const string BareNumber = "number_short";

    /// <summary>Whether this phrase picks a control by its name on <paramref name="screen"/>, so it has to wait for the screen it is meant for.</summary>
    public static bool NamesControl(PhraseMatch match, ScreenSnapshot screen) =>
        match.Pattern.Slot == SlotKind.Control || NumberAsName(match, screen) is not null
        || match.Pattern.Slot == SlotKind.Window && WindowTitles.For(match.Pattern, match.SlotText, screen) is { Window: null }; // a tab

    /// <summary>
    /// 28 Dec 2026: "go to YouTube" with a link or a tab of that name on the screen means to go there. The link only got the
    /// keyboard cursor, so it looked as if nothing had happened. "focus YouTube" still does just that.
    /// </summary>
    private static bool GoesTo(PhraseMatch match) =>
        match.Command.Action == IntentAction.Focus && match.Pattern.Slot == SlotKind.Control && match.Pattern.Prefix is ["go", ..];

    /// <summary>
    /// The controls a name is looked for among. There is no going to a heading or a picture ("go to YouTube" on YouTube's own page is
    /// not its title), but words that OCR read may be a button that Windows does not name.
    /// </summary>
    private static IReadOnlyList<ControlInfo> Named(ScreenSnapshot screen, bool goesTo) =>
        goesTo ? [.. screen.Controls.Where(c => c.Source is not null || !LevenshteinControlMatcher.OnlyShows(c))] : screen.Controls;

    /// <summary>Going there is pressing it: a link, a tab, a button, a folder in a list. A switch is not flipped by going to it, and a box gets the cursor.</summary>
    private static bool IsPressed(ControlInfo control) =>
        control.ControlType is not ("Edit" or "ComboBox" or "Document" or "Slider" or "Spinner")
        && !control.Patterns.Contains(ControlPattern.Toggle)
        && (control.Source is not null || control.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.SelectionItem));

    /// <summary>
    /// The controls the name may mean. 28 Dec 2026: words beside or over something to press that has the same name
    /// (Settings writes "Display orientation" next to the list of that name) are no choice of their own; the app asked
    /// "Which Display orientation? There are 2".
    /// </summary>
    private List<ControlScore> Meant(IReadOnlyList<ControlScore> ranked)
    {
        var close = ranked.Where(r => Score.AtLeast(r.Score, _t.ClarifyFloor)).ToList();
        var pressed = close.Where(c => !LevenshteinControlMatcher.OnlyShows(c.Control)).Select(c => TextNorm.Simplify(c.Control.Name)).ToHashSet(StringComparer.Ordinal);
        return [.. close.Where(c => !LevenshteinControlMatcher.OnlyShows(c.Control) || !pressed.Contains(TextNorm.Simplify(c.Control.Name)))];
    }

    /// <summary>
    /// What to ask about: the best control and the next one, and, since 23 Dec 2026, every other control with the
    /// name of either ("click delete" with a Delete on each row): each has its own number on the screen.
    /// </summary>
    private List<ControlScore> Choices(IReadOnlyList<ControlScore> candidates)
    {
        var near = candidates.Where(c => Score.AtMost(candidates[0].Score - c.Score, _t.ClarifyWithin)).ToList();
        var names = near.Take(2).Select(c => TextNorm.Simplify(c.Control.Name)).ToHashSet(StringComparer.Ordinal);
        return [.. near.Where(c => names.Contains(TextNorm.Simplify(c.Control.Name)))];
    }

    /// <summary>
    /// A &lt;control&gt; phrase whose spoken name fits no control on screen: no clear match and
    /// no two close enough to ask about. <see cref="Build"/> would give kind none.
    /// </summary>
    public bool FindsNoControl(PhraseMatch match, ScreenSnapshot screen)
    {
        if (!NamesControl(match, screen) || match.Command.Id == BareNumber || match.Pattern.Slot == SlotKind.Window) return false;
        var ranked = matcher.RankSpoken(NumberAsName(match, screen) ?? match.SlotText, Named(screen, GoesTo(match)));
        var candidates = Meant(ranked);
        var clarify = candidates.Count >= 2 && Score.AtMost(candidates[0].Score - candidates[1].Score, _t.ClarifyWithin);
        return !clarify && (ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, _t.ControlAccept));
    }

    private static IntentTarget? TargetOf(CommandDef command, ScreenSnapshot screen) => command.Target switch
    {
        CommandTarget.FocusedField => Targets.FocusedField(screen),
        CommandTarget.FocusedWindow => Targets.FocusedWindow(screen),
        _ => null,
    };

    /// <summary>
    /// Command mode, but not a usable command: nothing matched, or a check failed. Never typed;
    /// kind none says what was heard and the closest phrase, for a "did you mean" hint.
    /// </summary>
    private static Intent NotACommand(RouteResult route, SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock)
    {
        var checks = route.Decision.Checks;
        var reason = !checks.KnownPhrase ? "no_match"
            : !checks.ValidInState ? "not_valid_in_state"
            : !checks.SaidAlone ? "not_said_alone"
            : "not_confident";
        var args = new JsonObject
        {
            ["heard"] = string.Join(' ', route.Body.Select(t => t.Text)),
            ["matched_phrase"] = route.Match?.Pattern.Text,
            ["reason"] = reason,
        };
        // "next item" with no list, "heading one" inside one: the bar says which of the two.
        if (reason == "not_valid_in_state") args[NeedsListArg] = !route.Match!.Command.IsValidIn(ListState.None);
        var span = Timing.Span(speech, route.Body.Select(t => t.WordIndex));
        return IntentFactory.Make(speech, screen, intentId, clock, IntentKind.None, IntentAction.None, null, args, speech.Confidence, span);
    }

    /// <summary>
    /// A command phrase whose action contract v1 does not have ("forward", "louder", a bare
    /// number): kind none, reason needs_v2_action, args.v2_action naming it, so nothing runs and
    /// block 6b is not asked to guess something else.
    /// </summary>
    private static Intent NeedsV2(RouteResult route, PhraseMatch match, string wanted, SpeechResult speech, ScreenSnapshot screen,
        int intentId, IClock clock, (long Start, long End) span)
    {
        var args = new JsonObject
        {
            ["heard"] = string.Join(' ', route.Body.Select(t => t.Text)),
            ["matched_phrase"] = match.Pattern.Text,
            ["reason"] = ReasonNeedsV2,
            ["v2_action"] = wanted,
        };
        if (match.Pattern.Slot == SlotKind.Number) args["amount"] = NumberWords.TryParseAfter(match.SlotTokens.Select(t => t.Text).ToList(), match.Pattern.Prefix.Count > 0);
        return Make(speech, screen, intentId, clock, IntentKind.None, IntentAction.None, null, args, speech.Confidence, span);
    }

    /// <summary>
    /// Intent arg (15 Dec 2026, soft speech): the command was said on its own as a command phrase word
    /// for word, its slot as heard (a control matched at 1.0, an app by its name). Block 9 runs it
    /// from a lower confidence (SafetyGate.IsExactPhrase).
    /// </summary>
    public const string ExactPhraseArg = "exact_phrase";

    /// <summary>
    /// Intent arg (28 Dec 2026): the words were heard too unsurely to act on, but are most likely meant for the app
    /// (thresholds.held_ask_from, hands_free_ask_from), or the plan has a step to be sure about. Block 9 asks
    /// first, at any confidence, and does not drop it (SafetyGate.AskFirstArg).
    /// </summary>
    public const string AskFirstArg = "ask_first";

    /// <summary>
    /// Intent arg (Week 4): the matched control came from OCR ("ocr", or "uia_ocr" for a UI
    /// Automation control named from the screen). Absent for UI Automation's own names.
    /// </summary>
    public const string ControlSourceArg = "control_source";

    /// <summary>kind none: the phrase is a command whose action needs contract v2.</summary>
    public const string ReasonNeedsV2 = "needs_v2_action";

    /// <summary>"click 9" with no control c9 on this screen: kind none, args.number.</summary>
    public const string ReasonNoSuchNumber = "no_such_number";

    /// <summary>With reason not_valid_in_state: true for a command of a list said outside one, false for the other way round (28 Dec 2026).</summary>
    public const string NeedsListArg = "needs_list";

    /// <summary>With <see cref="ReasonNoSuchNumber"/>: false when no numbers were on the screen (28 Dec 2026).</summary>
    public const string NumbersShownArg = "numbers_shown";

    private static Intent Make(
        SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock,
        IntentKind kind, IntentAction action, IntentTarget? target, JsonObject args, double confidence, (long Start, long End) span) =>
        IntentFactory.Make(speech, screen, intentId, clock, kind, action, target, args, confidence, span);
}
