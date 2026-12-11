using System.Globalization;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// set_value (Phase 3, 10 Dec 2026): a text box, spinner or slider set to args.value through its
/// RangeValue pattern (a number) or Value pattern (text), then read back. Done only when the
/// read-back agrees. Undo puts the old value back.
/// </summary>
public sealed class SetValueHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel).ConfigureAwait(false);
        if (failure is not null) return failure;
        var wanted = context.Arg("value") ?? "";
        var name = context.TargetName;
        if (element!.Range is { } range && double.TryParse(wanted.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            var before = range.Value;
            var target = Math.Clamp(number, range.Min, range.Max);
            if (Math.Abs(before - target) < 0.5) return ActOutcome.Already(ExecMethod.UiAutomation, Say(name, Show(before)), Show(before));
            if (!element.TrySetRange(target)) return PatternMissing(context);
            double after = before;
            bool reached;
            using (context.Verifying())
            {
                reached = await WaitForAsync(() => Math.Abs((after = element.Range?.Value ?? before) - target) < 0.5, Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
            if (!reached) return NotChanged(context, ExecMethod.UiAutomation, Show(before), Show(after));
            return ActOutcome.Done(ExecMethod.UiAutomation, Say(name, Show(after)), verified: true) with
            {
                StateBefore = Show(before), StateAfter = Show(after), Undo = Undo.Of(IntentAction.SetValue, ("value", Show(before))),
            };
        }
        if (element.Value is not { } old) return PatternMissing(context);
        if (old == wanted) return ActOutcome.Already(ExecMethod.UiAutomation, Say(name, wanted), "same");
        if (!element.TrySetValue(wanted)) return PatternMissing(context);
        bool done;
        using (context.Verifying())
        {
            done = await WaitForAsync(() => element.Value == wanted, Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        // Text values stay out of the log (they may be private): lengths only.
        if (!done) return NotChanged(context, ExecMethod.UiAutomation, $"{old.Length} chars", $"{element.Value?.Length ?? 0} chars");
        return ActOutcome.Done(ExecMethod.UiAutomation, Say(name, wanted), verified: true) with
        {
            StateBefore = $"{old.Length} chars", StateAfter = $"{wanted.Length} chars", Sensitive = true,
        };
    }

    private static string Show(double value) => Math.Round(value, 1).ToString(CultureInfo.InvariantCulture);

    private static SayMessage Say(string name, string value) => Execution.Say.Of(SayKeys.ValueSet, ("name", name), ("value", value));
}

/// <summary>scroll_to (Phase 3): brings a control into view through its ScrollItem pattern.</summary>
public sealed class ScrollToHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel).ConfigureAwait(false);
        if (failure is not null) return failure;
        return element!.TryScrollIntoView()
            ? ActOutcome.Done(ExecMethod.UiAutomation, Say.Name(SayKeys.ScrolledTo, context.TargetName), verified: null)
            : PatternMissing(context);
    }
}
