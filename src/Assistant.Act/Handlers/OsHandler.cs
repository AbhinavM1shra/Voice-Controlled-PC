using System.Globalization;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Act.Resolve;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// Base for handlers that touch Windows: refuse what is not supported, run the pre-flight
/// checks (unless <paramref name="preFlight"/> is false: open_app, switch_app), then act.
/// </summary>
public abstract class OsHandler(ActPlatform platform, bool preFlight = true) : IActionHandler
{
    protected ActPlatform Platform { get; } = platform;

    protected ActTimings Timings => Platform.Timings;

    protected IWindowManager Windows => Platform.Windows;

    protected IElementResolver Resolver { get; } = new ElementResolver(platform);

    public async Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel)
    {
        if (Refuse(context) is { } refused) return refused;
        if (preFlight && await new PreFlight(Platform).CheckAsync(context, cancel).ConfigureAwait(false) is { } blocked) return blocked;
        return await ActAsync(context, cancel).ConfigureAwait(false);
    }

    /// <summary>Not-supported variants (for example select without scope all), before any check.</summary>
    protected virtual ActOutcome? Refuse(ActContext context) => null;

    protected abstract Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel);

    /// <summary>Finds the target (failed target_gone if not found) and, for a control, checks it is enabled.</summary>
    protected async Task<(IUiElement? Element, ActOutcome? Failure)> TargetAsync(ActContext context, CancellationToken cancel, TargetKind? kind = null)
    {
        var targetKind = kind ?? ActionTargets.Classify(context);
        var element = await Resolver.ResolveAsync(context, targetKind, cancel).ConfigureAwait(false);
        if (element is null) return (null, ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, context.TargetName)));
        if (targetKind == TargetKind.Control && PreFlight.CheckEnabled(element, context.TargetName) is { } disabled) return (null, disabled);
        return (element, null);
    }

    protected Task<bool> WaitForAsync(Func<bool> done, TimeSpan timeout, CancellationToken cancel) =>
        Waits.UntilAsync(done, timeout, Timings.Poll, cancel);

    /// <summary>The focused element, or null if UI Automation cannot say right now.</summary>
    protected IUiElement? FocusedOrNull()
    {
        try
        {
            return Platform.Tree.FocusedElement();
        }
        catch (ActException)
        {
            return null;
        }
    }

    /// <summary>What to call the foreground app: the intent's app, else the app table's name for its process, else the process.</summary>
    protected string AppLabel(ActContext context, nint window)
    {
        if (context.AppName is { Length: > 0 } app) return app;
        var process = Windows.ProcessName(Windows.ProcessIdOf(window));
        return AppTable.ForProcess(process)?.Name ?? process;
    }

    protected static ActOutcome PatternMissing(ActContext context) => ActOutcome.Failed(ActionErrors.PatternMissing,
        Say.Of(SayKeys.FailedPatternMissing, ("name", context.TargetName), ("action", ContractEnum.ToWire(context.Intent.Action))));

    protected static ActOutcome NotChanged(ActContext context, ExecMethod method, string? before, string? after) =>
        ActOutcome.Failed(ActionErrors.NotChanged, Say.Name(SayKeys.FailedNotChanged, context.TargetName), method, verified: false) with
        {
            StateBefore = before,
            StateAfter = after,
        };

    protected static string Percent(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}
