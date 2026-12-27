using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// Actions the assistant handles itself, with no OS call (method internal): pause_listening,
/// set_mode, captions_toggle, show_changes, none and ask_user. Part 2 has already changed its own
/// state; this only reports it. (stop is handled by the executor, which owns the queue.)
/// </summary>
public sealed class InternalHandler : IActionHandler
{
    public static IReadOnlyList<IntentAction> Actions { get; } =
    [
        IntentAction.PauseListening, IntentAction.SetMode, IntentAction.CaptionsToggle,
        IntentAction.ShowChanges, IntentAction.None, IntentAction.AskUser,
    ];

    public Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel)
    {
        var args = context.Intent.Args;
        var say = context.Intent.Action switch
        {
            IntentAction.AskUser => Clarify(args),
            IntentAction.PauseListening => Say.Of(SayKeys.ListeningPaused),
            IntentAction.SetMode => ModeChanged(args),
            IntentAction.CaptionsToggle => args["enabled"] is JsonValue v && v.TryGetValue<bool>(out var on) && !on
                ? Say.Of(SayKeys.CaptionsOff)
                : Say.Of(SayKeys.CaptionsOn),
            _ => null, // show_changes is shown by Part 2's UI; none says nothing
        };
        return Task.FromResult(ActOutcome.Done(ExecMethod.Internal, say));
    }

    /// <summary>clarify.ask {question, options}: options as a list of names.</summary>
    private static SayMessage Clarify(JsonObject args)
    {
        var question = args["question"] is JsonValue q && q.TryGetValue<string>(out var text) ? text : "";
        var names = new JsonArray();
        foreach (var option in args["options"] as JsonArray ?? [])
        {
            var name = option switch
            {
                JsonObject o when o["name"] is JsonValue n && n.TryGetValue<string>(out var s) => s,
                JsonValue v when v.TryGetValue<string>(out var s) => s,
                _ => null,
            };
            if (name is not null) names.Add(name);
        }
        return Say.Of(SayKeys.ClarifyAsk, ("question", question), ("options", names));
    }

    /// <summary>mode.changed with the set_mode args that matter: mode and dictation_style.</summary>
    private static SayMessage ModeChanged(JsonObject args)
    {
        var copy = new JsonObject();
        foreach (var key in new[] { "mode", "dictation_style" })
        {
            if (args[key] is { } value) copy[key] = value.DeepClone();
        }
        return new SayMessage(SayKeys.ModeChanged, copy);
    }
}

/// <summary>A set_mode that turns the camera or something of it off, after a yes (27 Dec 2026). Any other one goes on as before.</summary>
public sealed class HostSwitchHandler(ActPlatform platform, IActionHandler other) : IActionHandler
{
    public Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel)
    {
        if (Safety.SafetyGate.HostSwitch(context.Intent) is not { } command) return other.ExecuteAsync(context, cancel);
        return Task.FromResult(platform.Switches.Turn?.Invoke(command) == true ? ActOutcome.Done(ExecMethod.Internal, null) : ActOutcome.Failed(ActionErrors.NotChanged, Say.Name(SayKeys.FailedNotChanged, command.Replace('_', ' '))));
    }
}

/// <summary>The dispatch table: which handler runs each intent action.</summary>
public static class HandlerSet
{
    /// <summary>Only the internal actions; every other action gets not_supported.</summary>
    public static Dictionary<IntentAction, IActionHandler> Internal()
    {
        var handler = new InternalHandler();
        return InternalHandler.Actions.ToDictionary(a => a, IActionHandler (_) => handler);
    }

    /// <summary>
    /// Every action Block 10 performs. Not here, so not_supported: restore (stop is the executor's
    /// own). delete only removes the last dictation ("make that a command", "scratch that"); any
    /// other delete is not_supported. Lists and format since 2026-12-09 (review issue 4).
    /// </summary>
    /// <param name="installed">Installed apps (Block 12's app index) open_app and switch_app also know; null: the app table only.</param>
    /// <param name="capabilities">system_get / system_set (Phase 2): null, this computer's (volume, mute, brightness, dark mode, media).</param>
    public static Dictionary<IntentAction, IActionHandler> Create(ActPlatform platform, InstalledApps? installed = null,
        Capabilities.CapabilityRegistry? capabilities = null)
    {
        var set = Internal();
        set[IntentAction.Toggle] = new ToggleHandler(platform);
        set[IntentAction.Invoke] = new InvokeHandler(platform);
        set[IntentAction.Expand] = new ExpandCollapseHandler(platform, expand: true);
        set[IntentAction.Collapse] = new ExpandCollapseHandler(platform, expand: false);
        set[IntentAction.Focus] = new FocusHandler(platform);
        set[IntentAction.Scroll] = new ScrollHandler(platform);
        set[IntentAction.OpenApp] = new OpenAppHandler(platform, installed);
        set[IntentAction.SwitchApp] = new SwitchAppHandler(platform, installed);
        set[IntentAction.MinimizeWindow] = new MinimizeHandler(platform);
        set[IntentAction.CloseWindow] = new CloseWindowHandler(platform);
        set[IntentAction.TypeText] = new TypeTextHandler(platform);
        set[IntentAction.Delete] = new DeleteHandler(platform);
        var keys = new KeysHandler(platform);
        foreach (var action in KeysHandler.Actions) set[action] = keys;
        var lists = new ListHandler(platform);
        foreach (var action in ListHandler.Actions) set[action] = lists;
        set[IntentAction.Format] = new FormatHandler(platform);
        // Priority commands for the V1 gate (2026-12-09, review issue 5). click_number is an invoke
        // of control "cN", which Part 2 resolved into the target.
        set[IntentAction.PressKeys] = new PressKeysHandler(platform);
        set[IntentAction.ClickNumber] = new ClickNumberHandler(set[IntentAction.Invoke], new GridHandler(platform), new PointHandler(platform));
        set[IntentAction.ShowNumbers] = new ShowNumbersHandler(platform);
        set[IntentAction.MaximizeWindow] = new MaximizeHandler(platform);
        set[IntentAction.RestoreWindow] = new RestoreWindowHandler(platform);
        // Phase 2 (10 Dec 2026): only the planner sends these.
        var registry = capabilities ?? Capabilities.WindowsCapabilities.Create(platform.Input);
        set[IntentAction.SystemGet] = new SystemGetHandler(platform, registry);
        set[IntentAction.SystemSet] = new SystemSetHandler(platform, registry);
        set[IntentAction.Open] = new OpenHandler(platform, installed);
        // Phase 3 (10 Dec 2026): only the planner sends these.
        set[IntentAction.SetValue] = new SetValueHandler(platform);
        set[IntentAction.ScrollTo] = new ScrollToHandler(platform);
        // Vision lane (18 Dec 2026): pointing and gestures. Only --gesture sends these, and close_window with
        // args.point; without args.point close_window goes to its handler as before.
        var pointer = new PointerHandler(platform);
        foreach (var action in PointerHandler.Actions) set[action] = pointer;
        set[IntentAction.Describe] = new DescribeHandler();
        set[IntentAction.SetMode] = new HostSwitchHandler(platform, set[IntentAction.SetMode]);
        set[IntentAction.CloseWindow] = new QuitHostHandler(platform, new PointedCloseHandler(platform, set[IntentAction.CloseWindow]));
        return set;
    }
}
