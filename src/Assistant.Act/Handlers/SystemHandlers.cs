using System.ComponentModel;
using Assistant.Act.Capabilities;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// system_get (Phase 2, 10 Dec 2026): reads one capability (args.property) and says it: "Volume is 50%".
/// Touches no window, so no pre-flight.
/// </summary>
public sealed class SystemGetHandler(ActPlatform platform, CapabilityRegistry capabilities) : OsHandler(platform, preFlight: false)
{
    protected override Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var property = context.Arg("property") ?? "";
        if (capabilities.Find(property) is not { } capability)
            return Task.FromResult(ActOutcome.Failed(ActionErrors.PatternMissing, SystemHandlers.Failed(property, "no such property")));
        var value = capability.Read();
        return Task.FromResult(value is null
            ? ActOutcome.Failed(ActionErrors.PatternMissing, SystemHandlers.Failed(capability.Info.Name, "cannot be read"), ExecMethod.Win32)
            : ActOutcome.Done(ExecMethod.Win32, SystemHandlers.Value(capability.Info.Name, value), verified: true) with { StateAfter = value.ToString() });
    }
}

/// <summary>
/// system_set (Phase 2): sets a capability to args.value (absolute) or by args.change (relative),
/// then reads it back. Done only when the read-back agrees; the spoken result is the read-back.
/// </summary>
public sealed class SystemSetHandler(ActPlatform platform, CapabilityRegistry capabilities) : OsHandler(platform, preFlight: false)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var property = context.Arg("property") ?? "";
        CapabilityResult result;
        try
        {
            result = await capabilities.SetAsync(property, context.Intent.Args["value"], context.Intent.Args["change"], cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or Win32Exception
                                       or System.Management.ManagementException or UnauthorizedAccessException)
        {
            context.Note($"system_set {property}: {e.Message}");
            return ActOutcome.Failed(ActionErrors.Exception, SystemHandlers.Failed(property, "could not be set"), ExecMethod.Win32);
        }
        if (result.Problem is { } problem)
        {
            context.Note($"system_set: {problem}");
            return ActOutcome.Failed(ActionErrors.PatternMissing, SystemHandlers.Failed(result.Property, problem));
        }
        var before = result.Before?.ToString();
        if (result.After is null)
        {
            return ActOutcome.Done(ExecMethod.Win32, Say.Of(SayKeys.SystemDone, ("property", result.Property), ("value", result.Target.ToString())), verified: null)
                with { StateBefore = before, StateAfter = result.Target.ToString() };
        }
        if (!result.Verified)
        {
            return ActOutcome.Failed(ActionErrors.NotChanged, SystemHandlers.Failed(result.Property, $"read back {result.After}, not {result.Target}"), ExecMethod.Win32, verified: false)
                with { StateBefore = before, StateAfter = result.After.ToString() };
        }
        var say = SystemHandlers.Value(result.Property, result.After);
        var outcome = result.Before is { } b && SystemRequest.Agrees(result.Target, b) && b == result.After
            ? ActOutcome.Already(ExecMethod.Win32, say, result.After.ToString())
            : ActOutcome.Done(ExecMethod.Win32, say, verified: true);
        return outcome with { StateBefore = before, StateAfter = result.After.ToString() };
    }
}

/// <summary>
/// open (Phase 2): a Settings page (args.uri, which must be an ms-settings: URI; Part 2 looks it
/// up in data/settings-catalog.yaml) or an app (args.app, as open_app). Done when Settings is in front.
/// </summary>
public sealed class OpenHandler(ActPlatform platform, InstalledApps? installed = null) : OsHandler(platform, preFlight: false)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        if (context.Arg(WebSearch.Arg) is { Length: > 0 } words) return await SearchAsync(context, words, cancel).ConfigureAwait(false);
        var uri = context.Arg("uri");
        if (uri is null)
        {
            return context.Arg("app") is { Length: > 0 }
                ? await new OpenAppHandler(Platform, installed).ExecuteAsync(context, cancel).ConfigureAwait(false)
                : ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, context.Arg("target") ?? ""));
        }
        var name = context.Arg("name") ?? uri;
        if (!uri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) || uri.Any(char.IsWhiteSpace))
            return ActOutcome.Failed(ActionErrors.AppNotFound, Say.App(SayKeys.FailedAppNotFound, name));
        if (Windows.CloseEmptyShells("Settings") is > 0 and var shells) context.Note($"{shells} empty frame of Settings closed first");
        try
        {
            Platform.Launcher.Start(uri, "");
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            context.Note($"could not start {uri}: {e.Message}");
            return ActOutcome.Failed(ActionErrors.AppDidntOpen, Say.App(SayKeys.FailedAppNotFound, name), ExecMethod.Shell);
        }
        var settings = AppTable.Find("settings")!;
        bool front;
        using (context.Verifying())
        {
            front = await Waits.UntilAsync(() =>
            {
                var handle = Windows.Foreground();
                return Windows.TopLevelWindows().FirstOrDefault(w => w.Handle == handle) is { } w && settings.Owns(w) ? w : null;
            }, Timings.OpenWait, Timings.Poll, cancel).ConfigureAwait(false) is not null;
        }
        return front
            ? ActOutcome.Done(ExecMethod.Shell, Say.Name(SayKeys.SettingsOpened, name), verified: true) with { StateAfter = "foreground" }
            : ActOutcome.Failed(ActionErrors.AppDidntOpen, Say.App(SayKeys.FailedAppNotFound, name), ExecMethod.Shell, verified: false);
    }

    /// <summary>
    /// 23 Dec 2026: open the browser (args.app; none: the one in front), a new tab, the words, Enter. The same keys as
    /// the plan's four steps, so the person's own window, profile and search engine are used, but without a wait and a
    /// screen read between them: only for the address bar to have the cursor. If something else has it, nothing is typed.
    /// </summary>
    private async Task<ActOutcome> SearchAsync(ActContext context, string words, CancellationToken cancel)
    {
        var expected = context.ExpectedApp;
        if (context.Arg("app") is { Length: > 0 })
        {
            var opened = await new OpenAppHandler(Platform, installed).ExecuteAsync(context, cancel).ConfigureAwait(false);
            if (opened.Status is not (ActionStatus.Done or ActionStatus.Already)) return opened;
            expected = ForegroundApp();
            context.InFront = expected; // later steps are for the browser
        }
        var check = new ActContext(context.Intent, context.Screen, context.Time) { AskedOn = context.AskedOn, ExpectedApp = expected };
        if (await new Resolve.PreFlight(Platform).CheckAsync(check, cancel).ConfigureAwait(false) is { } blocked) return blocked;
        if (!SettleRule.IsBrowser(FrontProcess())) return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, context.Arg("app") ?? "the browser"));

        var before = Title();
        var had = FocusedOrNull();
        // An empty new tab is used as it is; one more would only be left behind.
        var blank = PressKeysHandler.LooksLikeNewTab(before);
        var newTab = !blank && context.Intent.Args[WebSearch.NewTabArg] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var wanted) && wanted;
        if (newTab) Platform.Input.Press(Key.Ctrl, Key.T);
        else Platform.Input.Press(Key.Ctrl, Key.L);
        bool ready;
        using (context.Verifying())
        {
            // A new tab has another title; without one the field that had the cursor before may be the page's own.
            ready = await WaitForAsync(() => TakesText(FocusedOrNull()) is true && (newTab ? Title() != before : blank || !StillIn(had)), Timings.FieldWait, cancel).ConfigureAwait(false);
        }
        if (!ready)
        {
            cancel.ThrowIfCancellationRequested();
            if (newTab) Platform.Input.Press(Key.Ctrl, Key.L); // the tab came late: its address bar, once more
            bool? now = null;
            using (context.Verifying()) await WaitForAsync(() => (now = TakesText(FocusedOrNull())) is true, Timings.FieldWait, cancel).ConfigureAwait(false);
            if (now is false)
            {
                const string why = "the address bar did not take the cursor";
                return ActOutcome.Failed(ActionErrors.FieldNotFocused, CheckFailed(context, why), ExecMethod.Keyboard, verified: false) with { StateAfter = why };
            }
            context.Note(now is null ? "cannot tell what has the cursor: typed anyway" : "the address bar was slow to take the cursor");
        }
        cancel.ThrowIfCancellationRequested();
        if (!SettleRule.IsBrowser(FrontProcess())) return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, context.Arg("app") ?? "the browser"));
        var tab = Title();
        Platform.Input.Type(words, cancel);
        cancel.ThrowIfCancellationRequested();
        // 28 Dec 2026: the browser completes "github.com" to a page visited there before, as a selection behind the cursor.
        // Delete takes that away again, and does nothing when there is none.
        Platform.Input.Press(Key.Delete);
        Platform.Input.Press(Key.Enter);
        bool loaded;
        using (context.Verifying()) loaded = await WaitForAsync(() => Title() != tab, Timings.ChangeWait * 2, cancel).ConfigureAwait(false);
        if (!loaded) context.Note("the page had not come yet"); // slow, not failed
        return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.WebSearched, ("text", words)), verified: loaded ? true : null);
    }

    private string FrontProcess()
    {
        var front = Windows.Foreground();
        return front == 0 ? "" : Windows.ProcessName(Windows.ProcessIdOf(front));
    }

    private string Title()
    {
        var front = Windows.Foreground();
        return Windows.TopLevelWindows().FirstOrDefault(w => w.Handle == front)?.Title ?? "";
    }

    /// <summary>What has the cursor takes text; null: not known.</summary>
    private static bool? TakesText(IUiElement? focused)
    {
        try
        {
            return focused is null ? null : focused.ControlType is "Edit" or "ComboBox";
        }
        catch (ActException)
        {
            return null;
        }
    }

    private bool StillIn(IUiElement? had)
    {
        try
        {
            return had is not null && FocusedOrNull() is { } now && now.SameAs(had);
        }
        catch (ActException)
        {
            return false;
        }
    }
}

/// <summary>The intent args of a web search done in one step (understand.yaml act.one_step_search, 23 Dec 2026).</summary>
public static class WebSearch
{
    /// <summary>What to type into the address bar: search words or an address.</summary>
    public const string Arg = "web";

    /// <summary>True: in a new tab; false: in the tab in front.</summary>
    public const string NewTabArg = "new_tab";
}

internal static class SystemHandlers
{
    public static SayMessage Value(string property, SystemValue value) =>
        Say.Of(SayKeys.SystemValue, ("property", property), ("value", value.ToString()));

    public static SayMessage Failed(string property, string problem) =>
        Say.Of(SayKeys.FailedSystem, ("property", property), ("problem", problem));
}
