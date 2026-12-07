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
/// gone within 1.5 s. A new dialog instead (a new window of the same process, or a window inside
/// it), for example "Save changes?": done, verified false, close.dialog_shown.
/// </summary>
public sealed class CloseWindowHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel, TargetKind.Window).ConfigureAwait(false);
        if (failure is not null) return failure;
        var handle = element!.WindowHandle is not 0 and var h ? h : Windows.Foreground();
        var processId = Windows.ProcessIdOf(handle);
        var app = AppLabel(context, handle);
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
        using (context.Verifying())
        {
            await WaitForAsync(() =>
            {
                if (!Windows.Exists(handle)) result = "closed";
                else if (Windows.TopLevelWindows().Any(w => w.ProcessId == processId && !ownWindows.Contains(w.Handle))) result = "dialog";
                else if (childWindows >= 0 && ChildWindows(element) > childWindows) result = "dialog";
                return result != "open";
            }, Timings.CloseWait, cancel).ConfigureAwait(false);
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

    /// <summary>Windows inside the window; -1 if it cannot be read (it may be closing).</summary>
    private static int ChildWindows(IUiElement window)
    {
        try
        {
            return window.ChildWindowCount();
        }
        catch (ActException)
        {
            return -1;
        }
    }
}
