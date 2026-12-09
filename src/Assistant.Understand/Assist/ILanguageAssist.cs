using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// A small language model that interprets a command the grammar could not (block 6b). The
/// runtime (OpenVINO Model Server, Foundry Local, none) sits behind this, so block 6 never
/// changes when it does. It only completes short text: the menu number Part 2 asked for, or an
/// app name. <see cref="SlmEscalation"/> owns the menu, so it knows what the answer means, and
/// still checks every part of the intent it builds.
/// </summary>
public interface ILanguageAssist
{
    /// <summary>False until the runtime has answered once; false again after it fails.</summary>
    bool IsAvailable { get; }

    /// <summary>The runtime's model id, or "" when unknown.</summary>
    string Model => "";

    /// <summary>Null when there is no answer (unreachable, timed out, an error).</summary>
    Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct);
}

/// <summary>For <c>:slm status</c>.</summary>
public interface IDescribeAssist
{
    string Describe();
}

public enum SlmAsk
{
    /// <summary>Which menu item did the user mean? Answer: one number, 0 for none.</summary>
    Pick,
    /// <summary>The picked item needs an app: which one? Answer: its name.</summary>
    AppName,
    /// <summary>The prompt up to the menu, sent ahead of time so the server has read it already. Answer ignored.</summary>
    Prewarm,
    /// <summary>
    /// Block 6b's first question on a screen with controls: the same as <see cref="Pick"/>, but the
    /// menu holds only the commands without a control (the first items of the full menu, same
    /// numbers). A sure pick there is used; anything else asks <see cref="Pick"/> with the full menu.
    /// </summary>
    PickCommand,
}

/// <param name="SystemPrompt">The fixed part: the task and the rules. Cacheable.</param>
/// <param name="UserPrompt">The live part: app, focus, the numbered menu, recent commands, what was heard.</param>
/// <param name="MaxTokens">How long the answer may be: 1 for a menu number (up to 3 digits is one token).</param>
/// <param name="Heard">The words, for fakes and logs.</param>
/// <param name="Reason">Why the grammar failed (no_match, not_said_alone, no_control_match).</param>
/// <param name="Menu">The menu in the user prompt; item n is Menu[n - 1].</param>
public sealed record SlmRequest(string SystemPrompt, string UserPrompt, int MaxTokens, string Heard, string Reason,
    IReadOnlyList<MenuItem> Menu, SlmAsk Ask = SlmAsk.Pick);

/// <summary>What the model wrote.</summary>
/// <param name="Probability">How likely the model found exactly this answer (the product of its
/// tokens' probabilities), when the runtime reports them; else null.</param>
public sealed record SlmReply(string Text, double? Probability)
{
    /// <summary>The runtime's model id.</summary>
    public string Model { get; init; } = "";

    public long LatencyMs { get; init; }
}

/// <summary>
/// One thing the user could have meant: a command from commands.yaml, with a control from the
/// screen if its pattern has a &lt;control&gt; slot.
/// </summary>
/// <param name="Number">1-based, as shown to the model.</param>
/// <param name="Label">How it reads in the menu: "click Send", "scroll down", "switch to &lt;app&gt;".</param>
public sealed record MenuItem(int Number, string Label, ActionSpec Spec, CommandDef Command, ControlInfo? Control);

/// <summary>
/// The answer as menu picks. Today's number-only reply gives command (one pick) or
/// not_a_command (0); clarify and plan are kept for an answer format that names several picks.
/// </summary>
/// <param name="Result">command | clarify | plan | not_a_command.</param>
/// <param name="Picks">Menu numbers: one for a command, the options for clarify, the steps of a plan.</param>
/// <param name="App">The app's name, for an item with an &lt;app&gt; slot.</param>
/// <param name="Amount">A number the user said, for an item with a &lt;number&gt; slot.</param>
public sealed record SlmAnswer(string Result, IReadOnlyList<int> Picks, string? App, int? Amount, double Confidence);

/// <summary>
/// What the picks mean, in actions and controls: the form <see cref="SlmEscalation.Validate"/>
/// checks and maps to an intent.
/// </summary>
/// <param name="Result">command | plan | clarify | not_a_command.</param>
public sealed record SlmResponse(
    string Result,
    IReadOnlyList<SlmStep> Steps,
    string? Question,
    IReadOnlyList<SlmOption> Options,
    double Confidence)
{
    public string Model { get; init; } = "";
}

/// <param name="ControlId">A control in the current snapshot, or null for actions without one.</param>
/// <param name="ControlName">Only for a step after switch_app / open_app, whose window is not on
/// screen yet: the control's name, for Part 4 to resolve once it is.</param>
public sealed record SlmStep(string Action, string? ControlId, JsonObject Args, string? ControlName = null);

public sealed record SlmOption(string ControlId, string Name);

/// <summary>No model: grammar only.</summary>
public sealed class NullAssist : ILanguageAssist, IDescribeAssist
{
    public static readonly NullAssist Instance = new();

    public bool IsAvailable => false;

    public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(null);

    public string Describe() => "none (grammar only)";
}
