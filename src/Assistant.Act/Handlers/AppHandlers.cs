using System.ComponentModel;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>An app open_app can start, and how to recognise its top-level windows.</summary>
/// <param name="Name">What to call it when speaking.</param>
/// <param name="Launch">What the shell starts.</param>
/// <param name="Aliases">args.app values that mean this app (lowercase, single spaces).</param>
/// <param name="Arguments">Command-line arguments for <paramref name="Launch"/> ("" for none).</param>
public sealed record AppEntry(
    string Name, string Launch, IReadOnlyList<string> Aliases, IReadOnlyList<string> Processes, Func<TopWindow, bool> Owns, string Arguments = "");

/// <summary>The apps open_app knows. Others: app_not_found.</summary>
public static class AppTable
{
    public static IReadOnlyList<AppEntry> Entries { get; } =
    [
        new("Notepad", "notepad.exe", ["notepad"], ["notepad"], w => Is(w, "notepad")),
        // /w: a blank document, not the Start screen, so there is text to type into and Bold to toggle.
        new("Word", "winword.exe", ["word", "microsoft word", "ms word", "winword"], ["winword"],
            w => Is(w, "winword") && w.ClassName == "OpusApp", Arguments: "/w"),
        new("Edge", "msedge.exe", ["edge", "microsoft edge", "msedge"], ["msedge"],
            w => Is(w, "msedge") && w.ClassName == "Chrome_WidgetWin_1"),
        // explorer.exe also owns the taskbar and desktop; only its folder windows count.
        new("File Explorer", "explorer.exe", ["explorer", "file explorer", "windows explorer"], ["explorer"],
            w => Is(w, "explorer") && w.ClassName == "CabinetWClass"),
        // Settings is a packaged app: its window belongs to ApplicationFrameHost.
        new("Settings", "ms-settings:", ["settings", "windows settings"], ["systemsettings"],
            w => Is(w, "systemsettings") || (Is(w, "applicationframehost") && w.Title == "Settings")),
    ];

    public static AppEntry? Find(string? app) => app is null ? null : Entries.FirstOrDefault(e => e.Aliases.Contains(Simplify(app)));

    public static AppEntry? ForProcess(string process) =>
        Entries.FirstOrDefault(e => e.Processes.Contains(process.ToLowerInvariant()));

    /// <summary>"Microsoft  Word" -> "microsoft word".</summary>
    public static string Simplify(string text) =>
        string.Join(' ', text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static bool Is(TopWindow window, string process) => string.Equals(window.ProcessName, process, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// open_app: an app from <see cref="AppTable"/>. Already has a window: switch to it. Otherwise
/// shell-start it and poll the top-level windows for a new one of that app (8 s).
/// No pre-flight: it does not type into the foreground window.
/// </summary>
public sealed class OpenAppHandler(ActPlatform platform) : OsHandler(platform, preFlight: false)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var app = context.Arg("app") ?? "";
        if (AppTable.Find(app) is not { } entry) return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, app));

        var windows = Windows.TopLevelWindows();
        if (windows.FirstOrDefault(entry.Owns) is { } existing)
        {
            context.Note($"{entry.Name} already has a window: switching to it");
            return await new SwitchAppHandler(Platform).SwitchToAsync(context, existing, entry.Name, cancel).ConfigureAwait(false);
        }

        var before = windows.Select(w => w.Handle).ToHashSet();
        try
        {
            Platform.Launcher.Start(entry.Launch, entry.Arguments);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            context.Note($"could not start {entry.Launch}: {e.Message}");
            return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, entry.Name), ExecMethod.Shell);
        }

        TopWindow? opened;
        using (context.Verifying())
        {
            opened = await Waits.UntilAsync(
                () => Windows.TopLevelWindows().FirstOrDefault(w => entry.Owns(w) && !before.Contains(w.Handle)),
                Timings.OpenWait, Timings.Poll, cancel).ConfigureAwait(false);
        }
        if (opened is null)
        {
            return ActOutcome.Failed(ActionErrors.AppDidntOpen, Say.App(SayKeys.FailedAppDidntOpen, entry.Name), ExecMethod.Shell, verified: false);
        }
        return ActOutcome.Done(ExecMethod.Shell, Say.App(SayKeys.AppOpened, entry.Name), verified: true) with
        {
            StateBefore = "closed",
            StateAfter = "open",
        };
    }
}

/// <summary>
/// switch_app: finds the app's top-level window (app table, else process name, else title),
/// restores it if minimized, brings it to the front and checks GetForegroundWindow.
/// </summary>
public sealed class SwitchAppHandler(ActPlatform platform) : OsHandler(platform, preFlight: false)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var app = context.Arg("app") ?? context.Intent.Target?.App ?? "";
        var (window, name) = FindWindow(Windows.TopLevelWindows(), app);
        if (window is null) return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, name));
        return await SwitchToAsync(context, window, name, cancel).ConfigureAwait(false);
    }

    /// <summary>The app's top-level window (app table, else process name, else title) and what to call the app.</summary>
    public static (TopWindow? Window, string Name) FindWindow(IReadOnlyList<TopWindow> windows, string app)
    {
        var entry = AppTable.Find(app);
        var window = entry is not null ? windows.FirstOrDefault(entry.Owns) : ByName(windows, app);
        return (window, entry?.Name ?? app);
    }

    public async Task<ActOutcome> SwitchToAsync(ActContext context, TopWindow window, string name, CancellationToken cancel)
    {
        var minimized = Windows.IsMinimized(window.Handle);
        if (!minimized && Windows.Foreground() == window.Handle)
        {
            return ActOutcome.Already(ExecMethod.Win32, Say.App(SayKeys.AppSwitched, name), "foreground");
        }
        var before = minimized ? "minimized" : "background";
        if (minimized) Windows.Restore(window.Handle);
        Windows.BringToFront(window.Handle);

        bool front;
        using (context.Verifying())
        {
            front = await WaitForAsync(() => Windows.Foreground() == window.Handle, Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        if (!front)
        {
            return ActOutcome.Failed(ActionErrors.NotChanged, Say.Name(SayKeys.FailedNotChanged, name), ExecMethod.Win32, verified: false) with
            {
                StateBefore = before,
                StateAfter = before,
            };
        }
        return ActOutcome.Done(ExecMethod.Win32, Say.App(SayKeys.AppSwitched, name), verified: true) with
        {
            StateBefore = before,
            StateAfter = "foreground",
        };
    }

    /// <summary>An app the table does not know: its process name ("outlook"), else a window title containing it ("WhatsApp").</summary>
    private static TopWindow? ByName(IReadOnlyList<TopWindow> windows, string app)
    {
        var simple = AppTable.Simplify(app);
        if (simple.Length == 0) return null;
        var squashed = simple.Replace(" ", "");
        var candidates = windows.Where(w => w.ClassName != "Progman" && w.ClassName != "Shell_TrayWnd").ToList();
        return candidates.FirstOrDefault(w => string.Equals(w.ProcessName, squashed, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(w => w.Title.Contains(simple, StringComparison.OrdinalIgnoreCase));
    }
}
