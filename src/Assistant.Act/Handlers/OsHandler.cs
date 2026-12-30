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
        var outcome = await ActAsync(context, cancel).ConfigureAwait(false);
        // Phase 4: a step that says done but did not check itself is checked now.
        if (outcome is { Status: ActionStatus.Done, Verified: null }) outcome = await AfterCheckAsync(context, outcome, cancel).ConfigureAwait(false);
        if (ChangesApp(context.Intent.Action) && outcome.Status is ActionStatus.Done or ActionStatus.Already)
        {
            context.InFront = ForegroundApp();
        }
        return outcome;
    }

    /// <summary>The actions after which another app can be in front: later steps of the utterance check against it.</summary>
    public static bool ChangesApp(IntentAction action) =>
        action is IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.CloseWindow or IntentAction.MinimizeWindow;

    /// <summary>The app in front now (process, and the app table's name for it), or null when Windows names none.</summary>
    protected FocusedApp? ForegroundApp()
    {
        var window = Windows.Foreground();
        if (window == 0) return null;
        var process = Windows.ProcessName(Windows.ProcessIdOf(window));
        return process.Length == 0 ? null : new FocusedApp(process, AppTable.ForProcess(process)?.Name ?? process, "");
    }

    /// <summary>
    /// Phase 4 (11 Dec 2026): the step's after-check, for a step that said done without checking
    /// itself. Null: nothing can be read back here (the result stays unverified). Never a guess:
    /// a check fails only on a state it read that is not what the step should have left.
    /// </summary>
    protected virtual Task<PostCheck?> CheckAsync(ActContext context, CancellationToken cancel) => Task.FromResult<PostCheck?>(null);

    private async Task<ActOutcome> AfterCheckAsync(ActContext context, ActOutcome done, CancellationToken cancel)
    {
        PostCheck? check;
        using (context.Verifying()) check = await CheckAsync(context, cancel).ConfigureAwait(false);
        if (check is null) return done;
        if (check.Passed) return done with { Verified = true };
        context.Note($"after-check failed: {check.Why}");
        if (check.Unsure) return done with { Verified = false };
        return ActOutcome.Failed(ActionErrors.NotChanged, CheckFailed(context, check.Why), done.Method, verified: false) with { StateAfter = check.Why };
    }

    /// <summary>failed.check: "couldn't {action} {name} because {why}".</summary>
    public static SayMessage CheckFailed(ActContext context, string why) => Say.Of(SayKeys.FailedCheck,
        ("action", ContractEnum.ToWire(context.Intent.Action)), ("name", context.TargetName), ("why", why));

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

    /// <summary>
    /// 23 Dec 2026 (act.check_picture): after a click, until ChangeWait is over, whether <paramref name="seen"/> (the
    /// window or the focus changed) or the small picture taken before it shows a change. A click whose effect is only
    /// drawn (a tab, an answer, a list) used to count as "no change was seen".
    /// </summary>
    protected async Task<bool> ClickChangedAsync(ActContext context, Func<bool> seen, CancellationToken cancel)
    {
        bool? picture = null;
        var changed = await WaitForAsync(() => seen() || (picture = Platform.Watch?.ChangedSince(context.Intent.IntentId)) == true, Timings.ChangeWait, cancel).ConfigureAwait(false);
        if (picture is { } p) context.Note(p ? "the picture of the window changed" : "nothing changed in the window's picture");
        return changed;
    }

    /// <summary>
    /// The window a click at the spot reaches, and this app's own bar when that lies over it (0: it does not). 28 Dec 2026: the
    /// bar is at the top of the screen, where browsers have their tabs, and 9 clicks were refused because of it (20 to 23 Dec).
    /// </summary>
    protected (nint Under, nint Bar) WindowUnder(IPointer pointer, int x, int y)
    {
        var top = pointer.WindowAt(x, y);
        if (top == 0 || top == Windows.Foreground() || Windows.ProcessIdOf(top) != Environment.ProcessId) return (top, 0);
        using var through = pointer.LetThrough(top);
        return through is null ? (top, 0) : (pointer.WindowAt(x, y), top);
    }

    /// <summary>The click, through the <paramref name="bar"/> when it lies over the spot: that stays out of the way until the app underneath has had time to take it.</summary>
    protected async Task<bool> ClickAsync(IPointer pointer, int x, int y, nint bar, CancellationToken cancel)
    {
        using var through = bar == 0 ? null : pointer.LetThrough(bar);
        if (!pointer.Click(x, y)) return false;
        if (through is not null) await Task.Delay(Timings.ClickThrough, cancel).ConfigureAwait(false);
        return true;
    }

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

    /// <summary>
    /// Focus is still where <paramref name="typed"/> went: the same element, or, when UI Automation
    /// could not say then or now, the same app. The delete of the last dictation, "bold that" and
    /// the space before the next dictation all need it.
    /// </summary>
    protected bool StillWhereTyped(ActContext context, TypedRecord typed, IUiElement? focused)
    {
        if (typed.Element is not null && focused is not null)
        {
            try
            {
                return typed.Element.SameAs(focused);
            }
            catch (ActException)
            {
                return false;
            }
        }
        return typed.Process is null || string.Equals(typed.Process, context.Screen?.FocusedApp.Process, StringComparison.OrdinalIgnoreCase);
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

/// <summary>Phase 4: an after-check's verdict and, when it failed, why in a few words ("no new tab or window appeared").</summary>
/// <param name="Unsure">28 Dec 2026: what was read may be wrong itself, so the step counts as done, with no change seen (verified false).</param>
public sealed record PostCheck(bool Passed, string Why, bool Unsure = false)
{
    public static readonly PostCheck Pass = new(true, "");

    public static PostCheck Fail(string why) => new(false, why);

    public static PostCheck NotSeen(string why) => new(false, why, Unsure: true);
}
