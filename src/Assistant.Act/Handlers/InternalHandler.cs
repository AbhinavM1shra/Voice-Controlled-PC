using System.Text.Json.Nodes;
using Assistant.Act.Execution;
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

/// <summary>The dispatch table: which handler runs each intent action.</summary>
public static class HandlerSet
{
    /// <summary>Only the internal actions; every other action gets not_supported.</summary>
    public static Dictionary<IntentAction, IActionHandler> Internal()
    {
        var handler = new InternalHandler();
        return InternalHandler.Actions.ToDictionary(a => a, IActionHandler (_) => handler);
    }
}
