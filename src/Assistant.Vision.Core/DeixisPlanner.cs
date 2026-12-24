using System.Globalization;
using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>What a pointing phrase becomes: intents for Block 8 (in order), or a line for the user when nothing is done.</summary>
/// <param name="Say">Said when nothing runs ("Nothing to click here..."); null otherwise.</param>
/// <param name="Outcomes">How each pointing word was resolved, in order (for vision.deixis).</param>
public sealed record DeixisPlan(ModeDecision Decision, IReadOnlyList<Intent> Intents, string? Say, IReadOnlyList<(DeicticWord Word, DeixisOutcome Outcome)> Outcomes)
{
    /// <summary>There was nothing to click where the pointer was. Where that is; null: the pointer was not seen.</summary>
    public (int X, int Y)? At { get; init; }

    /// <summary>The user wanted something clicked, and there was nothing: a program can say that at the pointer, too (24 Dec 2026).</summary>
    public bool NothingToClick => Say == DeixisPlanner.NothingNamed;
}

/// <summary>A top-level window under a point, as the Windows side reads it for "close that".</summary>
public sealed record WindowUnder(string Title, string App, bool InFront);

/// <summary>
/// Step 2: a resolved pointing phrase as contract intents, source speech+pointer. A control the pointer was on is
/// matched to the utterance's own snapshot (Block 12's read at the start of speech) so Block 10 finds it as it finds
/// any spoken target; one that is not in it is clicked where it was seen. Confidence: the lower of the speech
/// confidence and the winner's share. The phrase was said word for word, so the intents carry exact_phrase and
/// Block 9 judges them as it judges an exact spoken command: risky controls (Send, Delete) still ask first.
/// </summary>
public static class DeixisPlanner
{
    /// <summary>Notches the wheel turns for "scroll here".</summary>
    public const int ScrollNotches = 3;

    public const string NothingNamed = "Nothing to click here. Say “click here” to click this spot.";

    public static DeixisPlan Plan(DeicticRequest request, IReadOnlyList<DeixisOutcome> outcomes, SpeechResult speech, ScreenSnapshot snapshot,
        Func<int> nextId, long nowMs, double minShare, Func<int, int, WindowUnder?>? windowAt = null)
    {
        var decision = new ModeDecision
        {
            TMs = nowMs,
            UtteranceId = speech.UtteranceId,
            SnapshotId = Math.Max(1, snapshot.SnapshotId),
            Mode = Mode.Command,
            NormalizedText = request.Normalized,
            Checks = new ModeChecks(true, true, true, true),
            DictationStyle = DictationStyle.Clean,
        };
        var paired = request.Words.Zip(outcomes).ToList();
        var make = new Maker(request, speech, snapshot, nextId, nowMs);
        var first = outcomes[0];

        DeixisPlan Done(params Intent[] intents) => new(decision, intents, null, paired);
        DeixisPlan Tell(string say) => new(decision, [], say, paired);

        switch (request.Verb)
        {
            case DeixisVerb.ClickHere when first.Point is { } p:
                return Done(make.Point(IntentAction.ClickPoint, p, Named(first, minShare), ("button", "left"), ("clicks", 1)));
            case DeixisVerb.ScrollDownHere or DeixisVerb.ScrollUpHere when first.Point is { } p:
                return Done(make.Point(IntentAction.ScrollPoint, p, null,
                    ("direction", request.Verb == DeixisVerb.ScrollDownHere ? "down" : "up"), ("amount", ScrollNotches)));
            case DeixisVerb.ClickHere or DeixisVerb.ScrollDownHere or DeixisVerb.ScrollUpHere:
                return Tell("The pointer was not seen there: move it and say it again.");
            case DeixisVerb.Drag:
                return Drag(make, paired, minShare, Done, Tell);
            case DeixisVerb.Close:
                return Close(make, first, minShare, windowAt, Done, Tell);
        }

        // A control: this, that, it.
        switch (first.Choice)
        {
            case DeixisChoice.Control:
            {
                var control = first.Control!;
                var share = first.Candidates[0].Share;
                return request.Verb switch
                {
                    DeixisVerb.Click => Done(ControlClick(make, control, share)),
                    DeixisVerb.Select => Done(make.AtControl(IntentAction.ClickPoint, control, share, ("button", "left"), ("clicks", 1))),
                    DeixisVerb.DoubleClick => Done(make.AtControl(IntentAction.ClickPoint, control, share, ("button", "left"), ("clicks", 2))),
                    DeixisVerb.RightClick => Done(make.AtControl(IntentAction.ClickPoint, control, share, ("button", "right"), ("clicks", 1))),
                    // A file or another item opens with a double click (Invoke on it may only select it, or open it with
                    // something else); anything else opens as it is clicked.
                    DeixisVerb.Open => Done(ControlKinds.IsItem(control.ControlType)
                        ? make.AtControl(IntentAction.ClickPoint, control, share, ("button", "left"), ("clicks", 2))
                        : ControlClick(make, control, share)),
                    DeixisVerb.WhatIs => Done(Described(make.Control(IntentAction.Describe, control, share), control)),
                    _ => throw new ArgumentOutOfRangeException(nameof(request)),
                };
            }
            case DeixisChoice.Ask:
            {
                var options = first.Candidates.Take(2).ToList();
                var question = options.Count == 1
                    ? $"{Cap(ControlKinds.Describe(options[0].Control))}? Say \"click {options[0].Control.Name}\" to click it."
                    : $"{Cap(ControlKinds.Describe(options[0].Control))} or {ControlKinds.Describe(options[1].Control)}?";
                if (request.Verb is DeixisVerb.Click or DeixisVerb.Open or DeixisVerb.Select && options.Count == 2)
                    return Done(make.Clarify(question, options));
                if (request.Verb == DeixisVerb.WhatIs)
                    return Tell(options.Count == 1 ? $"Perhaps {ControlKinds.Describe(options[0].Control)}." : $"Either {ControlKinds.Describe(options[0].Control)} or {ControlKinds.Describe(options[1].Control)}.");
                return Tell(options.Count == 1 ? question : $"{question} Rest the pointer on one and say it again.");
            }
            default:
                return request.Verb == DeixisVerb.WhatIs ? Tell("Nothing named there.") : Tell(NothingNamed) with { At = first.Point };
        }
    }

    private static Intent Described(Intent intent, ControlRef control)
    {
        intent.Args["kind"] = ControlKinds.Words(control.ControlType);
        return intent;
    }

    /// <summary>A plain click on a control: Invoke as "click Bold" does (a toggle button is a toggle), or a click on an item.</summary>
    private static Intent ControlClick(Maker make, ControlRef control, double share)
    {
        // Invoke on a file in Explorer opens it; a click selects it.
        if (ControlKinds.IsItem(control.ControlType)) return make.AtControl(IntentAction.ClickPoint, control, share, ("button", "left"), ("clicks", 1));
        return make.Control(control.Patterns.Contains(ControlPattern.Toggle) ? IntentAction.Toggle : IntentAction.Invoke, control, share);
    }

    private static DeixisPlan Drag(Maker make, List<(DeicticWord Word, DeixisOutcome Outcome)> paired, double minShare,
        Func<Intent[], DeixisPlan> done, Func<string, DeixisPlan> tell)
    {
        var from = paired.First(p => p.Word.Slot == DeixisSlot.This).Outcome;
        var to = paired.First(p => p.Word.Slot == DeixisSlot.Here).Outcome;
        var start = from.Choice == DeixisChoice.Control ? from.Control!.Centre : from.Point;
        if (start is not { } s || to.Point is not { } t) return tell("The pointer was not seen there: point at it and say it again.");
        var fromControl = from.Choice == DeixisChoice.Control ? from.Control : null;
        var share = from.Choice == DeixisChoice.Control ? from.Candidates[0].Share : 1.0;
        return done(
        [
            make.Point(IntentAction.PointerDown, s, fromControl, share, ("button", "left")),
            make.Point(IntentAction.PointerMove, t, null, 1.0),
            make.Point(IntentAction.PointerUp, t, Named(to, minShare), 1.0, ("button", "left")),
        ]);
    }

    private static DeixisPlan Close(Maker make, DeixisOutcome first, double minShare, Func<int, int, WindowUnder?>? windowAt,
        Func<Intent[], DeixisPlan> done, Func<string, DeixisPlan> tell)
    {
        var tab = first.Control is { ControlType: "TabItem" } t ? (t, first.Candidates[0].Share)
            : first.Candidates.Where(c => c.Control.ControlType == "TabItem" && c.Share >= minShare - 1e-9).Select(c => ((ControlRef, double)?)c).FirstOrDefault();
        if (tab is { } found)
        {
            return done([make.AtControl(IntentAction.CloseWindow, found.Item1, found.Item2, ("scope", "tab"), ("point", Pair(found.Item1.Centre)))]);
        }
        if (first.Point is not { } p) return tell("The pointer was not seen there: point at it and say it again.");
        if (windowAt?.Invoke(p.X, p.Y) is not { } window) return tell("No window there to close.");
        var target = new IntentTarget(null, window.Title, "Window", window.App);
        return done([make.Make(IntentAction.CloseWindow, target, make.Speech.Confidence, ("scope", "window"), ("point", Pair(p)))]);
    }

    /// <summary>The control the spot is on, when one had enough of the window: Block 9 checks its name (a Send button asks).</summary>
    private static ControlRef? Named(DeixisOutcome outcome, double minShare) =>
        outcome.Candidates.Count > 0 && outcome.Candidates[0].Share >= minShare - 1e-9 ? outcome.Candidates[0].Control : null;

    private static JsonArray Pair((int X, int Y) p) => [p.X, p.Y];

    private static string Cap(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The snapshot's control that is this one: same name and type, rectangle within a few pixels, else overlapping most.</summary>
    public static ControlInfo? InSnapshot(ScreenSnapshot snapshot, ControlRef control)
    {
        var same = snapshot.Controls.Where(c => c.Name == control.Name && c.ControlType == control.ControlType && c.Rect.Count == 4).ToList();
        var exact = same.FirstOrDefault(c => ControlRef.Of(c).SameAs(control));
        if (exact is not null) return exact;
        return same
            .Select(c => (Control: c, Overlap: Overlap(c.Rect, control.Rect)))
            .Where(c => c.Overlap >= 0.5)
            .OrderByDescending(c => c.Overlap)
            .Select(c => c.Control)
            .FirstOrDefault();
    }

    /// <summary>Intersection over union of two [x, y, w, h] rectangles.</summary>
    public static double Overlap(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        var x1 = Math.Max(a[0], b[0]);
        var y1 = Math.Max(a[1], b[1]);
        var x2 = Math.Min(a[0] + a[2], b[0] + b[2]);
        var y2 = Math.Min(a[1] + a[3], b[1] + b[3]);
        if (x2 <= x1 || y2 <= y1) return 0;
        var inter = (double)(x2 - x1) * (y2 - y1);
        return inter / ((double)a[2] * a[3] + (double)b[2] * b[3] - inter);
    }

    private sealed class Maker(DeicticRequest request, SpeechResult speech, ScreenSnapshot snapshot, Func<int> nextId, long nowMs)
    {
        public SpeechResult Speech => speech;

        private long Start => request.Words.Count > 0 ? request.Words.Min(w => w.StartMs) : nowMs;
        private long End => request.Words.Count > 0 ? request.Words.Max(w => w.EndMs) : nowMs;

        public IntentTarget TargetOf(ControlRef control, out bool inSnapshot)
        {
            var seen = InSnapshot(snapshot, control);
            inSnapshot = seen is not null;
            return new IntentTarget(seen?.Id, control.Name, control.ControlType, snapshot.FocusedApp.Name);
        }

        /// <summary>An action on the control itself (invoke, toggle, describe). Not in the snapshot: clicked where it was seen.</summary>
        public Intent Control(IntentAction action, ControlRef control, double share)
        {
            var target = TargetOf(control, out var inSnapshot);
            if (!inSnapshot && action is IntentAction.Invoke or IntentAction.Toggle)
                return AtControl(IntentAction.ClickPoint, control, share, ("button", "left"), ("clicks", 1));
            return Make(action, target, Conf(share), ("share", Round(share)));
        }

        /// <summary>A pointer action at the control's centre, with the control as the target (Block 9 checks its name).</summary>
        public Intent AtControl(IntentAction action, ControlRef control, double share, params (string Name, JsonNode? Value)[] args)
        {
            var target = TargetOf(control, out _);
            var (x, y) = control.Centre;
            var all = new List<(string, JsonNode?)> { ("x", x), ("y", y), ("share", Round(share)) };
            all.AddRange(args);
            return Make(action, target, Conf(share), [.. all]);
        }

        public Intent Point(IntentAction action, (int X, int Y) at, ControlRef? on, params (string Name, JsonNode? Value)[] args) =>
            Point(action, at, on, 1.0, args);

        public Intent Point(IntentAction action, (int X, int Y) at, ControlRef? on, double share, params (string Name, JsonNode? Value)[] args)
        {
            var target = on is null ? null : TargetOf(on, out _);
            var all = new List<(string, JsonNode?)> { ("x", at.X), ("y", at.Y) };
            all.AddRange(args);
            return Make(action, target, Conf(share), [.. all]);
        }

        public Intent Clarify(string question, IReadOnlyList<(ControlRef Control, double Share)> options)
        {
            var list = new JsonArray();
            foreach (var (control, share) in options)
            {
                list.Add(new JsonObject { ["control_id"] = InSnapshot(snapshot, control)?.Id, ["name"] = control.Name, ["score"] = Round(share) });
            }
            var intent = Make(IntentAction.AskUser, null, speech.Confidence, ("question", question), ("options", list));
            return intent with { Kind = IntentKind.Clarify };
        }

        public Intent Make(IntentAction action, IntentTarget? target, double confidence, params (string Name, JsonNode? Value)[] args)
        {
            var json = new JsonObject
            {
                ["deixis"] = DeixisGrammar.Wire(request.Verb),
                ["words"] = new JsonArray([.. request.Words.Select(w => (JsonNode?)w.Word)]),
                ["exact_phrase"] = true,
            };
            foreach (var (name, value) in args) json[name] = value?.DeepClone();
            return new Intent
            {
                TMs = nowMs,
                IntentId = nextId(),
                UtteranceId = speech.UtteranceId,
                SnapshotId = Math.Max(1, snapshot.SnapshotId),
                Source = IntentSource.SpeechPointer,
                Kind = IntentKind.Command,
                Action = action,
                Target = target,
                Args = json,
                Confidence = Round(confidence),
                TStartMs = Math.Max(0, Start),
                TEndMs = Math.Max(0, End),
            };
        }

        private double Conf(double share) => Math.Min(speech.Confidence, share);

        private static double Round(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);
    }

    /// <summary>The vision.deixis line for one pointing word.</summary>
    public static VisionDeixis LogLine(string session, int utteranceId, DeicticWord word, DeixisOutcome outcome, long nowMs, int? intentId) => new()
    {
        TMs = nowMs,
        Session = session,
        UtteranceId = utteranceId,
        Word = word.Word,
        WordStartMs = Math.Max(0, word.StartMs),
        WordEndMs = Math.Max(0, word.EndMs),
        FromMs = Math.Max(0, outcome.FromMs),
        ToMs = Math.Max(0, outcome.ToMs),
        Samples = outcome.Samples,
        PointerSource = outcome.Source,
        Candidates = [.. outcome.Candidates.Take(5).Select(c => new DeixisCandidate(c.Control.Name, c.Control.ControlType, Math.Round(c.Share, 3)))],
        Choice = outcome.Choice,
        ChoiceName = outcome.Control?.Name,
        Point = outcome.Point is { } p ? [p.X, p.Y] : null,
        Why = outcome.Why,
        IntentId = intentId,
    };

    /// <summary>For the console: "this: the Bold button (0.82 of 36 samples)".</summary>
    public static string Line(DeicticWord word, DeixisOutcome outcome) => outcome.Choice switch
    {
        DeixisChoice.Control => $"\"{word.Word}\": {ControlKinds.Describe(outcome.Control!)} ({outcome.Candidates[0].Share.ToString("0.00", CultureInfo.InvariantCulture)} of {outcome.Samples} {outcome.Source?.ToString().ToLowerInvariant()} samples)",
        DeixisChoice.Point => $"\"{word.Word}\": the spot {outcome.Point!.Value.X},{outcome.Point.Value.Y} (median of {outcome.Samples} samples)",
        DeixisChoice.Ask => $"\"{word.Word}\": no control had {outcome.Samples} samples' majority ({string.Join(", ", outcome.Candidates.Take(3).Select(c => $"{c.Control.Name} {c.Share.ToString("0.00", CultureInfo.InvariantCulture)}"))})",
        _ => $"\"{word.Word}\": {(outcome.Why == "no_samples" ? "no pointer samples" : "nothing named under the pointer")}",
    };
}
