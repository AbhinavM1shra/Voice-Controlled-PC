using System.Text.Json.Nodes;

namespace Assistant.Understand.Assist;

/// <summary>
/// A small language model that interprets a command the grammar could not (block 6b). The
/// runtime (Foundry Local, OpenVINO Model Server, none) sits behind this, so block 6 never
/// changes when it does. Its answer is only a proposal: <see cref="SlmEscalation"/> validates
/// every part of it against commands.yaml and the current screen before it becomes an intent.
/// </summary>
public interface ILanguageAssist
{
    /// <summary>False until the runtime has answered once; false again after it fails.</summary>
    bool IsAvailable { get; }

    /// <summary>Null when there is no usable answer (unreachable, timed out, not JSON twice).</summary>
    Task<SlmResponse?> InterpretCommandAsync(SlmRequest request, CancellationToken ct);
}

/// <summary>For <c>:slm status</c>.</summary>
public interface IDescribeAssist
{
    string Describe();
}

/// <param name="SystemPrompt">The fixed part: rules, the allowed actions (from commands.yaml), the output shape. Cacheable.</param>
/// <param name="UserPrompt">The live part: app, focus, controls, recent commands, what was heard.</param>
/// <param name="OutputSchema">JSON schema of the answer, for runtimes that can enforce one.</param>
/// <param name="Heard">The words, for fakes and logs.</param>
/// <param name="Reason">Why the grammar failed (no_match, not_said_alone, no_control_match).</param>
public sealed record SlmRequest(string SystemPrompt, string UserPrompt, JsonObject OutputSchema, string Heard, string Reason);

/// <param name="Result">command | plan | clarify | not_a_command.</param>
public sealed record SlmResponse(
    string Result,
    IReadOnlyList<SlmStep> Steps,
    string? Question,
    IReadOnlyList<SlmOption> Options,
    double Confidence)
{
    /// <summary>The runtime's model id.</summary>
    public string Model { get; init; } = "";

    public long LatencyMs { get; init; }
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

    public Task<SlmResponse?> InterpretCommandAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmResponse?>(null);

    public string Describe() => "none (grammar only)";
}
