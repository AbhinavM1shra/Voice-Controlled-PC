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
}

internal static class SystemHandlers
{
    public static SayMessage Value(string property, SystemValue value) =>
        Say.Of(SayKeys.SystemValue, ("property", property), ("value", value.ToString()));

    public static SayMessage Failed(string property, string problem) =>
        Say.Of(SayKeys.FailedSystem, ("property", property), ("problem", problem));
}
