using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Act.Resolve;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>minimize_window: WindowPattern, falling back to ShowWindow. Undo = switch back to the app.</summary>
public sealed class MinimizeHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel, TargetKind.Window).ConfigureAwait(false);
        if (failure is not null) return failure;
        var handle = element!.WindowHandle is not 0 and var h ? h : Windows.Foreground();
        var app = AppLabel(context, handle);
        var undo = Undo.Of(IntentAction.SwitchApp, ("app", app));
        if (Windows.IsMinimized(handle)) return ActOutcome.Already(ExecMethod.Win32, Say.App(SayKeys.WindowMinimized, app), "minimized");

        var before = element.WindowState == WindowVisual.Maximized ? "maximized" : "normal";
        var method = ExecMethod.Win32;
        bool minimized = false;
        if (element.WindowState is not null)
        {
            method = ExecMethod.UiAutomation;
            element.SetWindowState(WindowVisual.Minimized);
            using (context.Verifying())
            {
                minimized = await WaitForAsync(() => Windows.IsMinimized(handle), Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
        }
        if (!minimized)
        {
            if (method == ExecMethod.UiAutomation) context.Note("WindowPattern did not minimize: using ShowWindow");
            method = ExecMethod.Win32;
            Windows.Minimize(handle);
            using (context.Verifying())
            {
                minimized = await WaitForAsync(() => Windows.IsMinimized(handle), Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
        }
        if (!minimized) return NotChanged(context, method, before, before);
        return ActOutcome.Done(method, Say.App(SayKeys.WindowMinimized, app), verified: true) with
        {
            StateBefore = before,
            StateAfter = "minimized",
            Undo = undo,
        };
    }
}

/// <summary>
/// close_window: WindowPattern.Close, falling back to WM_CLOSE. Verified when the window is
/// gone (or hidden) within 1.5 s; a window already hidden before the close is target_gone. A new dialog instead (a new window of the same process, or a window inside
/// it), for example "Save changes?": done, verified false, close.dialog_shown.
/// <para>
/// The handler remembers that dialog for <see cref="DialogMemory"/>. Closing it is the same as
/// pressing its Cancel: the app comes back, the next close asks again, round and round (seen with
/// Word: "close word", then "close window" on the save prompt). So close_window on the dialog its
/// own close opened is blocked, dialog_waiting, close.answer_dialog, with no OS call, and Block 11
/// tells the user to answer it ("click save", "click don't save", "click cancel"). Any other
/// window, other dialogs included, closes as before.
/// </para>
/// </summary>
public sealed class CloseWindowHandler(ActPlatform platform) : OsHandler(platform)
{
    /// <summary>How long the dialog a close opened is remembered.</summary>
    public static readonly TimeSpan DialogMemory = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private OpenedDialog? _opened;

    /// <summary>
    /// What the last close opened instead of closing: new top-level windows of the app, or (for a
    /// dialog drawn inside the window) the window and how many windows were inside it before.
    /// </summary>
    private sealed record OpenedDialog(IReadOnlySet<nint> Dialogs, nint Window, int ChildWindowsBefore, DateTimeOffset At);

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel, TargetKind.Window).ConfigureAwait(false);
        if (failure is not null) return failure;
        var handle = element!.WindowHandle is not 0 and var h ? h : Windows.Foreground();
        var processId = Windows.ProcessIdOf(handle);
        // 28 Dec 2026: closing the desktop is asking Windows to shut the computer down.
        if (TextInsertion.IsShell(handle, Windows.ProcessName(processId), Windows.ClassName(handle), ""))
        {
            context.Note("close_window: only the desktop or the taskbar is in front");
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, "a window to close"));
        }
        var app = AppLabel(context, handle);
        // Hidden before anything is done (an app that hides on close, still the foreground window):
        // there is nothing here to close, and "closed" would only mean "not shown". Live run, 14 Dec
        // 2026: five closes of Copilot's hidden window said done, verified, in 0 ms.
        if (!Windows.Exists(handle))
        {
            context.Note("the window was already hidden before the close: nothing was closed");
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, app)) with { StateBefore = "hidden" };
        }
        if (IsTheDialogTheLastCloseOpened(context, element, handle))
        {
            context.Note("close_window on the dialog the last close opened: not closed, that would cancel it; left for the user to answer");
            return ActOutcome.Blocked(ActionErrors.DialogWaiting, Say.App(SayKeys.CloseAnswerDialog, app));
        }
        var ownWindows = Windows.TopLevelWindows().Where(w => w.ProcessId == processId).Select(w => w.Handle).ToHashSet();
        var childWindows = ChildWindows(element);

        var method = ExecMethod.UiAutomation;
        try
        {
            if (element.WindowState is null) throw new InvalidOperationException("no Window pattern");
            element.CloseWindow();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            context.Note($"WindowPattern.Close failed ({e.Message}): posting WM_CLOSE");
            method = ExecMethod.Win32;
            Windows.PostClose(handle);
        }

        var result = "open";
        var dialogs = new HashSet<nint>();
        using (context.Verifying())
        {
            await WaitForAsync(() =>
            {
                if (!Windows.Exists(handle))
                {
                    result = "closed";
                    return true;
                }
                var opened = Windows.TopLevelWindows().Where(w => w.ProcessId == processId && !ownWindows.Contains(w.Handle)).Select(w => w.Handle).ToList();
                if (opened.Count > 0)
                {
                    dialogs.UnionWith(opened);
                    result = "dialog";
                }
                else if (childWindows >= 0 && ChildWindows(element) > childWindows) result = "dialog";
                return result != "open";
            }, Timings.CloseWait, cancel).ConfigureAwait(false);
        }
        lock (_lock)
        {
            _opened = result == "dialog" ? new OpenedDialog(dialogs, handle, childWindows, context.Time.GetUtcNow()) : null;
        }

        var say = result switch
        {
            "closed" => SayKeys.WindowClosed,
            "dialog" => SayKeys.CloseDialogShown,
            _ => SayKeys.CloseStillOpen,
        };
        return ActOutcome.Done(method, Say.App(say, app), verified: result == "closed") with
        {
            StateBefore = "open",
            StateAfter = result,
        };
    }

    /// <summary>
    /// The window to close is the dialog the last close opened, still open and within
    /// <see cref="DialogMemory"/>: one of the new top-level windows it saw, or the same window
    /// still holding more windows inside it than before that close.
    /// </summary>
    private bool IsTheDialogTheLastCloseOpened(ActContext context, IUiElement element, nint handle)
    {
        OpenedDialog? opened;
        lock (_lock) opened = _opened;
        if (opened is null || context.Time.GetUtcNow() - opened.At > DialogMemory) return false;
        if (opened.Dialogs.Contains(handle)) return Windows.Exists(handle);
        return handle == opened.Window && opened.ChildWindowsBefore >= 0 && ChildWindows(element) > opened.ChildWindowsBefore;
    }

    /// <summary>
    /// Windows inside the window; -1 if it cannot be read (it may be closing). Any failure counts:
    /// closing an Edge window threw a COMException (E_UNEXPECTED) here mid-close, and the close was
    /// reported as failed (2026-12-10).
    /// </summary>
    private static int ChildWindows(IUiElement window)
    {
        try
        {
            return window.ChildWindowCount();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return -1;
        }
    }
}
