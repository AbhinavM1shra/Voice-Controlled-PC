using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Routing;

namespace Assistant.Understand.Commands;

/// <summary>
/// Block 6: turn a matched command phrase into an intent. Resolves the &lt;control&gt; slot
/// against the screen; confidence = speech confidence x match score.
/// </summary>
public sealed class CommandEngine(UnderstandConfig config, IControlMatcher matcher, ListStateMachine lists)
{
    private readonly Thresholds _t = config.Thresholds;

    public Intent Build(RouteResult route, SpeechResult speech, ScreenSnapshot screen, PipelineState state, int intentId, IClock clock)
    {
        var match = route.Match ?? throw new InvalidOperationException("Command mode needs a phrase match.");
        var command = match.Command;
        var span = Timing.Span(speech, route.Body.Skip(match.Start).Take(match.End - match.Start).Select(t => t.WordIndex));

        var kind = IntentKind.Command;
        var action = command.Action;
        IntentTarget? target;
        var args = (JsonObject)command.Args.DeepClone();
        var matchScore = 1.0;

        switch (match.Pattern.Slot)
        {
            case SlotKind.Control:
            {
                var ranked = matcher.Rank(match.SlotText, screen.Controls);
                var candidates = ranked.Where(r => Score.AtLeast(r.Score, _t.ClarifyFloor)).ToList();
                if (candidates.Count >= 2 && Score.AtMost(candidates[0].Score - candidates[1].Score, _t.ClarifyWithin))
                {
                    // Two plausible controls: ask, don't guess (example E).
                    var options = candidates.Take(2).Select(c => new ClarifyOption(c.Control.Id, c.Control.Name, c.Score)).ToList();
                    return Make(speech, screen, intentId, clock, IntentKind.Clarify, IntentAction.AskUser, null,
                        IntentArgs.From(new ClarifyArgs($"{options[0].Name}, or {options[1].Name}?", options)),
                        speech.Confidence, span);
                }
                if (ranked.Count == 0 || !Score.AtLeast(ranked[0].Score, _t.ControlAccept))
                {
                    var best = ranked.Count == 0 ? null : ranked[0];
                    var none = new JsonObject
                    {
                        ["matched_phrase"] = match.Pattern.Text,
                        ["control_query"] = match.SlotText,
                        ["best_match"] = best is null ? null : IntentArgs.From(new ClarifyOption(best.Control.Id, best.Control.Name, best.Score)),
                    };
                    return Make(speech, screen, intentId, clock, IntentKind.None, IntentAction.None, null, none, speech.Confidence, span);
                }
                matchScore = ranked[0].Score;
                target = Targets.Of(ranked[0].Control, screen);
                args["matched_phrase"] = match.Pattern.Text;
                args["match_score"] = matchScore;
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
                args["app"] = match.SlotText;
                break;
            default:
                target = command.Target switch
                {
                    CommandTarget.FocusedField => Targets.FocusedField(screen),
                    CommandTarget.FocusedWindow => Targets.FocusedWindow(screen),
                    _ => null,
                };
                break;
        }

        if (ListStateMachine.Handles(action))
        {
            args = lists.Apply(action, args, screen, state);
        }

        return Make(speech, screen, intentId, clock, kind, action, target, args, Score.Round(speech.Confidence * matchScore), span);
    }

    private static Intent Make(
        SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock,
        IntentKind kind, IntentAction action, IntentTarget? target, JsonObject args, double confidence, (long Start, long End) span) =>
        IntentFactory.Make(speech, screen, intentId, clock, kind, action, target, args, confidence, span);
}
