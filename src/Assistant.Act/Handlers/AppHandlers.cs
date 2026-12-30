using System.ComponentModel;
using System.Diagnostics;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>An app open_app can start, and how to recognise its top-level windows.</summary>
/// <param name="Name">What to call it when speaking.</param>
/// <param name="Launch">What the shell starts.</param>
/// <param name="Aliases">args.app values that mean this app (lowercase, single spaces).</param>
/// <param name="Arguments">Command-line arguments for <paramref name="Launch"/> ("" for none).</param>
/// <param name="IsFolder">A folder: any new window of File Explorer is it, whatever its title.</param>
public sealed record AppEntry(
    string Name, string Launch, IReadOnlyList<string> Aliases, IReadOnlyList<string> Processes, Func<TopWindow, bool> Owns, string Arguments = "", bool IsFolder = false);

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
        new("File Explorer", "explorer.exe", ["explorer", "file explorer", "windows explorer"], ["explorer"], IsFolderWindow),
        // Settings is a packaged app: its window belongs to ApplicationFrameHost.
        new("Settings", "ms-settings:", ["settings", "windows settings"], ["systemsettings"],
            w => Is(w, "systemsettings") || (Is(w, "applicationframehost") && w.Title == "Settings")),
    ];

    /// <summary>What the folders below are called in Part 2 and for the speech model: as they are said after "open".</summary>
    public static IReadOnlyList<string> FolderNames { get; } =
        ["downloads folder", "documents folder", "pictures folder", "screenshots folder", "music folder", "videos folder", "desktop folder", "downloads", "documents", "pictures", "screenshots",
         "recycle bin", "this pc"];

    /// <summary>
    /// 29 Dec 2026: the folders everybody has, by their own names in the shell, as they may lie in OneDrive. "Open downloads"
    /// and "my pictures" were apps that are not there. An installed app of the same name goes first.
    /// </summary>
    public static IReadOnlyList<AppEntry> Folders { get; } =
    [
        Folder("Downloads", "shell:Downloads", "download folder"),
        Folder("Documents", "shell:Personal", "document folder"),
        Folder("Pictures", "shell:My Pictures", "picture folder", "images folder"),
        Folder("Screenshots", "shell:Screenshots", "screenshot folder"),
        Folder("Music", "shell:My Music"),
        Folder("Videos", "shell:My Video", "video folder"),
        Folder("Desktop", "shell:Desktop"),
        Folder("Recycle Bin", "shell:RecycleBinFolder", "trash"),
        Folder("This PC", "shell:MyComputerFolder", "my computer", "my pc", "this computer"),
    ];

    /// <summary>
    /// 29 Dec 2026: parts of Windows that are in no list of apps. "Open device manager" was asked about as "open task manager".
    /// </summary>
    public static IReadOnlyList<AppEntry> Tools { get; } =
    [
        new("Device Manager", "devmgmt.msc", ["device manager"], ["mmc"], w => Is(w, "mmc") && w.Title == "Device Manager"),
        new("Disk Management", "diskmgmt.msc", ["disk management"], ["mmc"], w => Is(w, "mmc") && w.Title == "Disk Management"),
    ];

    public static AppEntry? FindTool(string? name) => name is null ? null : Tools.FirstOrDefault(t => t.Aliases.Contains(Simplify(name)));

    /// <summary>The folder a name means: "downloads", "my downloads", "the downloads folder".</summary>
    public static AppEntry? FindFolder(string? name)
    {
        if (name is null) return null;
        var words = Simplify(name);
        while (true)
        {
            var bare = words.EndsWith(" folder", StringComparison.Ordinal) ? words[..^" folder".Length] : words;
            if (Folders.FirstOrDefault(f => f.Aliases.Contains(words) || f.Aliases.Contains(bare)) is { } folder) return folder;
            if (new[] { "to ", "the ", "my " }.FirstOrDefault(s => words.StartsWith(s, StringComparison.Ordinal)) is not { } start) return null;
            words = words[start.Length..];
        }
    }

    /// <summary>Its window is one of File Explorer called "Downloads", "Downloads - File Explorer" or "Downloads and 2 more tabs - File Explorer".</summary>
    private static AppEntry Folder(string name, string place, params string[] others) =>
        new(name, "explorer.exe", [name.ToLowerInvariant(), .. others], ["explorer"], w => IsFolderWindow(w) && Shows(w.Title, name), Arguments: place, IsFolder: true);

    /// <summary>And not "Downloads 2024", which is another folder.</summary>
    private static bool Shows(string title, string folder) =>
        title.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && title[folder.Length..] is "" or [' ', '-', ..] or [' ', 'a', 'n', 'd', ' ', ..];

    /// <summary>explorer.exe also owns the taskbar and the desktop.</summary>
    internal static bool IsFolderWindow(TopWindow window) => Is(window, "explorer") && window.ClassName == "CabinetWClass";

    public static AppEntry? Find(string? app) => app is null ? null : Entries.FirstOrDefault(e => e.Aliases.Contains(Simplify(app)));

    public static AppEntry? ForProcess(string process) =>
        Entries.FirstOrDefault(e => e.Processes.Contains(process.ToLowerInvariant()));

    /// <summary>"Microsoft  Word" -> "microsoft word".</summary>
    public static string Simplify(string text) =>
        string.Join(' ', Clean(text).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>A name without the end of its sentence: "claude." was looked for with its full stop, and not found (28 Dec 2026). "Paint.NET" and "Notepad++" stay.</summary>
    public static string Clean(string name) => name.Trim().TrimEnd('.', ',', '!', '?', ';', ':', '"', '”', ' ').TrimStart('"', '“', ' ');

    private static bool Is(TopWindow window, string process) => string.Equals(window.ProcessName, process, StringComparison.OrdinalIgnoreCase);
}

/// <summary>An installed app from Block 12's app index: a Start-menu shortcut, for apps <see cref="AppTable"/> does not know.</summary>
/// <param name="Name">Its display name ("Spotify").</param>
/// <param name="Shortcut">The shortcut the shell starts (.lnk, .url or .appref-ms).</param>
/// <param name="Aliases">args.app values that mean it ("spotify"; "edge" for "Microsoft Edge").</param>
public sealed record InstalledApp(string Name, string Shortcut, IReadOnlyList<string> Aliases);

/// <summary>Installed apps by spoken name (the first app to claim a name keeps it).</summary>
public sealed class InstalledApps
{
    private readonly Dictionary<string, InstalledApp> _byAlias = new(StringComparer.Ordinal);

    public InstalledApps(IEnumerable<InstalledApp> apps)
    {
        foreach (var app in apps)
        foreach (var alias in app.Aliases.Append(app.Name))
        {
            var key = AppTable.Simplify(alias);
            if (key.Length > 0) _byAlias.TryAdd(key, app);
        }
    }

    public static InstalledApps None { get; } = new([]);

    public int Count => _byAlias.Values.Distinct().Count();

    /// <summary>Each app once.</summary>
    public IReadOnlyList<InstalledApp> All => [.. _byAlias.Values.Distinct()];

    public InstalledApp? Find(string? app) => app is null ? null : _byAlias.GetValueOrDefault(AppTable.Simplify(app));
}

/// <summary>
/// open_app: an app from <see cref="AppTable"/>, else an installed app (its Start-menu shortcut).
/// Already has a window: switch to it. Otherwise shell-start it and poll the top-level windows
/// for a new one of that app (8 s). No pre-flight: it does not type into the foreground window.
/// </summary>
public sealed class OpenAppHandler(ActPlatform platform, InstalledApps? installed = null) : OsHandler(platform, preFlight: false)
{
    private readonly InstalledApps _installed = installed ?? InstalledApps.None;

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var app = AppTable.Clean(context.Arg("app") ?? "");
        // One window, by its title: there is nothing to start when it is gone.
        if (context.Arg(OpenWindow.Arg) is not null) return await new SwitchAppHandler(Platform, _installed).ExecuteAsync(context, cancel).ConfigureAwait(false);
        var known = AppTable.Find(app);
        if (known is null && _installed.Find(app) is { } other)
        {
            return other.Shortcut == HostProgram.Shortcut ? await new HostWindowHandler(Platform).ShowAsync(context, cancel).ConfigureAwait(false)
                : await OpenInstalledAsync(context, other, cancel).ConfigureAwait(false);
        }
        if ((known ?? AppTable.FindFolder(app) ?? AppTable.FindTool(app)) is not { } entry) return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, app));

        var windows = Windows.TopLevelWindows();
        if (windows.FirstOrDefault(entry.Owns) is { } existing)
        {
            context.Note($"{entry.Name} already has a window: switching to it");
            return await new SwitchAppHandler(Platform).SwitchToAsync(context, existing, entry.Name, cancel).ConfigureAwait(false);
        }

        if (Windows.CloseEmptyShells(entry.Name) is > 0 and var shells) context.Note($"{shells} empty frame of {entry.Name} closed first");
        try
        {
            Platform.Launcher.Start(entry.Launch, entry.Arguments);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            context.Note($"could not start {entry.Launch}: {e.Message}");
            return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, entry.Name), ExecMethod.Shell);
        }

        var before = windows.Select(w => w.Handle).ToHashSet();
        // None was its window before. File Explorer can show a folder in a window that was there, as another tab, and Windows may call it something else.
        var (opened, goesOn) = await ItsWindowAsync(context, () =>
        {
            var now = Windows.TopLevelWindows();
            return now.FirstOrDefault(entry.Owns) ?? (entry.IsFolder ? now.FirstOrDefault(w => AppTable.IsFolderWindow(w) && !before.Contains(w.Handle)) : null);
        }, cancel).ConfigureAwait(false);
        if (goesOn) return StillOpening(context, entry.Name);
        if (opened is null)
        {
            return ActOutcome.Failed(ActionErrors.AppDidntOpen, Say.App(SayKeys.FailedAppDidntOpen, entry.Name), ExecMethod.Shell, verified: false);
        }
        // Phase 4: it must also be in front (checked and noted; if not, brought up once more, else failed).
        return await InFrontAsync(context, opened, ActOutcome.Done(ExecMethod.Shell, Say.App(SayKeys.AppOpened, entry.Name), verified: true) with
        {
            StateBefore = "closed",
            StateAfter = "open",
        }, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// The window of the app that was just started, or null after OpenWait. GoesOn: something else that was said waits, so this ends and the window is
    /// waited for in the background (<see cref="SlowOpening"/>). Not for a web search, which types into the window that comes.
    /// </summary>
    private async Task<(TopWindow? Opened, bool GoesOn)> ItsWindowAsync(ActContext context, Func<TopWindow?> find, CancellationToken cancel)
    {
        TopWindow? opened = null;
        var clock = Stopwatch.StartNew();
        var mayGoOn = context.Intent.Action is IntentAction.OpenApp or IntentAction.SwitchApp;
        bool ended;
        using (context.Verifying())
        {
            ended = await WaitForAsync(() => (opened = find()) is not null || (mayGoOn && clock.Elapsed >= Timings.OpenWaitWhenAsked && Platform.Opening.SomethingWaits()),
                Timings.OpenWait, cancel).ConfigureAwait(false);
        }
        if (opened is not null || !ended) return (opened, false);
        Platform.Opening.GoOn(() => Waits.UntilAsync(() => find() is not null, Timings.OpenWait - clock.Elapsed, Timings.Poll, CancellationToken.None));
        return (null, true);
    }

    private static ActOutcome StillOpening(ActContext context, string name)
    {
        context.Note("something else was said: no longer waited for its window");
        return ActOutcome.Done(ExecMethod.Shell, Say.App(SayKeys.AppOpening, name)) with { StateBefore = "closed", StateAfter = "opening" };
    }

    /// <summary>
    /// Phase 4: the new window (or another window of its process) is in front. Not in front:
    /// brought up once by its window, and failed (failed.check) if it still is not.
    /// </summary>
    private async Task<ActOutcome> InFrontAsync(ActContext context, TopWindow opened, ActOutcome done, CancellationToken cancel)
    {
        bool front;
        using (context.Verifying()) front = await WaitForAsync(() => InFront(opened), Timings.ChangeWait * 2, cancel).ConfigureAwait(false);
        if (front) return done;
        const string why = "it opened behind another window";
        context.Note($"after-check failed: {why}");
        if (Windows.Exists(opened.Handle) && Windows.BringToFront(opened.Handle))
        {
            context.Note("tried once more on the other path");
            using (context.Verifying()) front = await WaitForAsync(() => InFront(opened), Timings.ChangeWait, cancel).ConfigureAwait(false);
            if (front) return done;
        }
        return ActOutcome.Failed(ActionErrors.NotChanged, CheckFailed(context, why), ExecMethod.Shell, verified: false) with { StateAfter = why };
    }

    private bool InFront(TopWindow opened)
    {
        var front = Windows.Foreground();
        if (front == 0) return false;
        if (front == opened.Handle) return true;
        var process = Windows.ProcessName(Windows.ProcessIdOf(front));
        return process.Length > 0 && string.Equals(process, opened.ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// An app known only by its shortcut: its window is found by name (process, else title).
    /// After the launch, a new window with its name, else the first new window of any app.
    /// </summary>
    private async Task<ActOutcome> OpenInstalledAsync(ActContext context, InstalledApp app, CancellationToken cancel)
    {
        var windows = Windows.TopLevelWindows();
        if (SwitchAppHandler.ByName(windows, app.Name) is { } existing)
        {
            context.Note($"{app.Name} already has a window: switching to it");
            return await new SwitchAppHandler(Platform).SwitchToAsync(context, existing, app.Name, cancel).ConfigureAwait(false);
        }

        if (Windows.CloseEmptyShells(app.Name) is > 0 and var shells) context.Note($"{shells} empty frame of {app.Name} closed first");
        var before = windows.Select(w => w.Handle).ToHashSet();
        try
        {
            Platform.Launcher.Start(app.Shortcut, "");
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            context.Note($"could not start {app.Shortcut}: {e.Message}");
            return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, app.Name), ExecMethod.Shell);
        }

        var (opened, goesOn) = await ItsWindowAsync(context, () =>
        {
            var fresh = Windows.TopLevelWindows().Where(w => !before.Contains(w.Handle) && !SwitchAppHandler.IsShell(w)).ToList();
            return SwitchAppHandler.ByName(fresh, app.Name) ?? fresh.FirstOrDefault();
        }, cancel).ConfigureAwait(false);
        if (goesOn) return StillOpening(context, app.Name);
        if (opened is null)
        {
            return ActOutcome.Failed(ActionErrors.AppDidntOpen, Say.App(SayKeys.FailedAppDidntOpen, app.Name), ExecMethod.Shell, verified: false);
        }
        context.Note($"started {app.Shortcut}: \"{opened.Title}\" ({opened.ProcessName})");
        return await InFrontAsync(context, opened, ActOutcome.Done(ExecMethod.Shell, Say.App(SayKeys.AppOpened, app.Name), verified: true) with
        {
            StateBefore = "closed",
            StateAfter = "open",
        }, cancel).ConfigureAwait(false);
    }
}

/// <summary>
/// "open" and "switch to" for the program all this runs in (<see cref="HostProgram"/>). It may have hidden its window, which
/// then can't be found like another app's, so it is asked to show it itself.
/// </summary>
internal sealed class HostWindowHandler(ActPlatform platform) : OsHandler(platform, preFlight: false)
{
    public Task<ActOutcome> ShowAsync(ActContext context, CancellationToken cancel) => ActAsync(context, cancel);

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        if (Platform.Host is not { } host) return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, context.Arg("app") ?? ""));
        if (IsInFront()) return ActOutcome.Already(ExecMethod.Win32, Say.App(SayKeys.AppSwitched, host.Name), "foreground");
        host.Show();
        bool front;
        using (context.Verifying())
        {
            front = await WaitForAsync(IsInFront, Timings.ChangeWait * 2, cancel).ConfigureAwait(false);
            // Windows doesn't always let a program come to the front by itself.
            if (!front && Windows.TopLevelWindows().FirstOrDefault(w => w.ProcessId == Environment.ProcessId && !Windows.IsOverlay(w.Handle)) is { } window)
            {
                context.Note("shown behind another window: brought to the front");
                Windows.BringToFront(window.Handle);
                front = await WaitForAsync(IsInFront, Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
        }
        if (!front) return ActOutcome.Failed(ActionErrors.AppDidntOpen, Say.App(SayKeys.FailedAppDidntOpen, host.Name), ExecMethod.Win32, verified: false);
        return ActOutcome.Done(ExecMethod.Win32, Say.App(SayKeys.AppSwitched, host.Name), verified: true) with { StateBefore = "background", StateAfter = "foreground" };
    }

    private bool IsInFront() => Windows.Foreground() is var front and not 0 && Windows.ProcessIdOf(front) == Environment.ProcessId && Windows.Exists(front) && !Windows.IsOverlay(front);
}

/// <summary>
/// "Quit voice control" (24 Dec 2026): a close_window for the program all this runs in. It doesn't matter which window is in front, so nothing about that is
/// checked. The program quits by itself, as from its own menu; this answers before that. Any other close goes on as before.
/// </summary>
public sealed class QuitHostHandler(ActPlatform platform, IActionHandler other) : IActionHandler
{
    public Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel)
    {
        if (!Safety.SafetyGate.IsQuitHost(context.Intent)) return other.ExecuteAsync(context, cancel);
        if (platform.Host?.Quit is not { } quit) return Task.FromResult(ActOutcome.Failed(ActionErrors.NotChanged, Say.Name(SayKeys.FailedNotChanged, platform.Host?.Name ?? "")));
        context.Note("this program was asked to quit");
        quit();
        return Task.FromResult(ActOutcome.Done(ExecMethod.Internal, null));
    }
}

/// <summary>
/// switch_app: finds the app's top-level window (app table, else process name, else title),
/// restores it if minimized, brings it to the front and checks GetForegroundWindow.
/// </summary>
public sealed class SwitchAppHandler(ActPlatform platform, InstalledApps? installed = null) : OsHandler(platform, preFlight: false)
{
    /// <summary>args.or_open true (29 Dec 2026): "switch to spotify", which has no window, opens it. A plan that switches to an app to close it says nothing of this.</summary>
    public const string OrOpenArg = "or_open";

    private readonly InstalledApps _installed = installed ?? InstalledApps.None;

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var app = AppTable.Clean(context.Arg("app") ?? context.Intent.Target?.App ?? "");
        if (_installed.Find(app) is { Shortcut: HostProgram.Shortcut }) return await new HostWindowHandler(Platform).ShowAsync(context, cancel).ConfigureAwait(false);
        var all = Windows.TopLevelWindows();
        var (window, name) = FindWindow(all, app, _installed);
        if (Titled(all, context, app, _installed) is { } titled) window = titled;
        // That window is gone or shows something else, and the app has others: which of them is not known.
        else if (context.Arg(OpenWindow.Arg) is not null && window is not null && all.Count(w => !IsShell(w) && w.ProcessName == window.ProcessName) > 1) window = null;
        // A packaged app is found by the process inside its frame.
        if (window is null && app.Length > 0) window = AppFrames.Find(all, app, AppFrames.ChildProcesses);
        if (window is null && (OpensInstead(context) || OrOpens(context.Intent)) && context.Intent.Args[OnlyIfOpenArg] is null && context.Arg(OpenWindow.Arg) is null
            && (AppTable.Find(app) ?? AppTable.FindFolder(app) ?? AppTable.FindTool(app)) is var opens && (opens is not null || _installed.Find(app) is not null))
        {
            context.Note($"{name} has no window: opening it");
            return await new OpenAppHandler(Platform, _installed).ExecuteAsync(context, cancel).ConfigureAwait(false);
        }
        if (window is null) return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, name));
        return await SwitchToAsync(context, window, name, cancel).ConfigureAwait(false);
    }

    /// <summary>The intent arg for "switch to X" when only an open X is meant: "switch to X and close it" must not open it first.</summary>
    public const string OnlyIfOpenArg = "only_if_open";

    /// <summary>
    /// 28 Dec 2026: "switch to Chrome" with Chrome closed failed, and the user said "open Chrome". A plan has its own way on when it fails, and a gesture
    /// or a button is about what is open.
    /// </summary>
    private static bool OpensInstead(ActContext context) =>
        context.Intent.Action == IntentAction.SwitchApp && context.Intent.Source == IntentSource.Speech && context.Arg("source") != "slm"
        && context.Intent.Args[OnlyIfOpenArg] is null && context.Arg("app") is not null;

    public static bool OrOpens(Intent intent) => intent.Args[OrOpenArg] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var opens) && opens;

    /// <summary>
    /// The app's top-level window (app table, else process name, else title) and what to call the
    /// app. An installed app ("vs code" for "Visual Studio Code") is looked for by its display name first.
    /// </summary>
    public static (TopWindow? Window, string Name) FindWindow(IReadOnlyList<TopWindow> windows, string app, InstalledApps? installed = null)
    {
        if (AppTable.Find(app) is { } entry) return (windows.FirstOrDefault(entry.Owns), entry.Name);
        if (installed?.Find(app) is { } known) return (ByName(windows, known.Name) ?? ByName(windows, app), known.Name);
        if ((AppTable.FindFolder(app) ?? AppTable.FindTool(app)) is { } folder) return (windows.FirstOrDefault(folder.Owns), folder.Name);
        return (ByName(windows, app), app);
    }

    /// <summary>
    /// 28 Dec 2026: the window of args.window, a title as the snapshot gives it (cut at 40 characters, without the app's
    /// name), before others one of the app itself. Null: none was given, or no window has that title any more.
    /// </summary>
    internal static TopWindow? Titled(IReadOnlyList<TopWindow> windows, ActContext context, string app, InstalledApps installed)
    {
        if (context.Arg(OpenWindow.Arg)?.TrimEnd('…') is not { Length: > 0 } title) return null;
        var process = FindWindow(windows, app, installed).Window?.ProcessName;
        var open = windows.Where(w => !IsShell(w)).OrderBy(w => w.ProcessName == process ? 0 : 1).ToList(); // else in the order of their use
        return open.FirstOrDefault(w => w.Title.TrimStart().StartsWith(title, StringComparison.OrdinalIgnoreCase))
            ?? open.FirstOrDefault(w => w.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
            // "(1) Inbox" is "(2) Inbox" by now.
            ?? (Letters(title) is { Length: > 0 } letters && open.Where(w => Letters(w.Title).StartsWith(letters, StringComparison.Ordinal)).ToList() is [var one] ? one : null);

        static string Letters(string text) => string.Concat(text.Where(char.IsLetter)).ToLowerInvariant();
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
    internal static TopWindow? ByName(IReadOnlyList<TopWindow> windows, string app)
    {
        var simple = AppTable.Simplify(app);
        if (simple.Length == 0) return null;
        var squashed = simple.Replace(" ", "");
        var candidates = windows.Where(w => !IsShell(w)).ToList();
        return candidates.FirstOrDefault(w => string.Equals(w.ProcessName, squashed, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(w => w.Title.Contains(simple, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The desktop and the taskbar: windows of explorer.exe that are not apps.</summary>
    internal static bool IsShell(TopWindow window) => window.ClassName is "Progman" or "Shell_TrayWnd";
}
