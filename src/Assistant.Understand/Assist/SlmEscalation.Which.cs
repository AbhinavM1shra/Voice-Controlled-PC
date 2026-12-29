using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Commands;

namespace Assistant.Understand.Assist;

/// <summary>
/// 28 Dec 2026 (live run on amazon.in): "click add to cart" asks which one, as there is one on every product. The same wish in other words goes to the
/// model, whose answer is a name, and the first button of that name was pressed: four sentences pressed three products' buttons. Now it asks as well.
/// </summary>
public sealed partial class SlmEscalation
{
    /// <summary>The question in place of the model's click on a name that several controls have; null: there is one, or the step is no such click.</summary>
    /// <remarks>The plan ends with it: the number that is said is a command of its own.</remarks>
    private Intent? AskWhich(PlanRun run, BoundStep bound, ScreenSnapshot screen, int intentId, IClock clock)
    {
        var step = run.Steps[run.Current];
        if (step.Tool is not (SlmPlanner.Click or SlmPlanner.UiInvoke) || bound.Target?.ControlId is not { } id) return null;
        if (screen.Controls.FirstOrDefault(c => c.Id == id) is not { } one) return null;
        var same = CommandEngine.SameNamed(one, screen.Controls);
        if (same.Count < 2) return null;
        var question = CommandEngine.WhichOf(ControlNames.Short(one.Name.Trim()), same.Count);
        var args = IntentArgs.From(new ClarifyArgs(question, [.. same.Select(c => new ClarifyOption(c.Id, c.Name, 1))]));
        args["heard"] = Heard(run.Grammar);
        args["source"] = "slm";
        var left = run.Steps.Count - run.Current - 1;
        Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1} of {run.Steps.Count}: {same.Count} called \"{one.Name}\": asked which one{(left > 0 ? $", and the {left} after it left out" : "")}");
        return run.Grammar with
        {
            IntentId = intentId,
            SnapshotId = screen.SnapshotId,
            TMs = clock.NowMs,
            Kind = IntentKind.Clarify,
            Action = IntentAction.AskUser,
            Target = null,
            Args = args,
            Confidence = Score.Round(run.Confidence),
        };
    }
}
