using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// A small language model that interprets a command the grammar could not (block 6b). The
/// runtime (Foundry Local, OpenVINO Model Server, none) sits behind this, so block 6 never
/// changes when it does. The model only picks numbers from a menu Part 2 built from
/// commands.yaml and the screen; <see cref="SlmEscalation"/> turns the picks into an intent
/// and still checks every part of it.
/// </summary>
public interface ILanguageAssist
{
    /// <summary>False until the runtime has answered once; false again after it fails.</summary>
    bool IsAvailable { get; }

    /// <summary>The runtime's model id, or "" when unknown.</summary>
    string Model => "";

    /// <summary>Null when there is no usable answer (unreachable, timed out, not JSON twice).</summary>
    Task<SlmAnswer?> InterpretCommandAsync(SlmRequest request, CancellationToken ct);
}

/// <summary>For <c>:slm status</c>.</summary>
public interface IDescribeAssist
{
    string Describe();
}

/// <param name="SystemPrompt">The fixed part: the task, the rules, the answer shape. Cacheable.</param>
/// <param name="UserPrompt">The live part: app, focus, recent commands, the numbered menu, what was heard.</param>
/// <param name="OutputSchema">JSON schema of the answer, for runtimes that can enforce one.</param>
/// <param name="Heard">The words, for fakes and logs.</param>
/// <param name="Reason">Why the grammar failed (no_match, not_said_alone, no_control_match).</param>
/// <param name="Menu">The menu in the user prompt; item n is Menu[n - 1].</param>
public sealed record SlmRequest(string SystemPrompt, string UserPrompt, JsonObject OutputSchema, string Heard, string Reason,
    IReadOnlyList<MenuItem> Menu);

/// <summary>
/// One thing the user could have meant: a command from commands.yaml, with a control from the
/// screen if its pattern has a &lt;control&gt; slot.
/// </summary>
/// <param name="Number">1-based, as shown to the model.</param>
/// <param name="Label">How it reads in the menu: "click Send", "scroll down", "switch to &lt;app&gt;".</param>
public sealed record MenuItem(int Number, string Label, ActionSpec Spec, CommandDef Command, ControlInfo? Control);

/// <summary>The model's answer, shape only.</summary>
/// <param name="Result">command | clarify | plan | not_a_command.</param>
/// <param name="Picks">Menu numbers: one for a command, the options for clarify, the steps of a plan.</param>
/// <param name="App">The app's name, for an item with an &lt;app&gt; slot.</param>
/// <param name="Amount">A number the user said, for an item with a &lt;number&gt; slot.</param>
public sealed record SlmAnswer(string Result, IReadOnlyList<int> Picks, string? App, int? Amount, double Confidence)
{
    /// <summary>The runtime's model id.</summary>
    public string Model { get; init; } = "";

    public long LatencyMs { get; init; }
}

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

    public Task<SlmAnswer?> InterpretCommandAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmAnswer?>(null);

    public string Describe() => "none (grammar only)";
}
