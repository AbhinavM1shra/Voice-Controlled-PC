using System.Text.Json.Nodes;
using Assistant.Understand.Assist;

namespace Assistant.Understand.Tests.Support;

/// <summary>A scripted SLM: answers from a function, counts calls, can be slow or unavailable.</summary>
public sealed class FakeAssist(Func<SlmRequest, SlmResponse?> answer) : ILanguageAssist
{
    public bool IsAvailable { get; set; } = true;

    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public List<SlmRequest> Calls { get; } = [];

    public async Task<SlmResponse?> InterpretCommandAsync(SlmRequest request, CancellationToken ct)
    {
        Calls.Add(request);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        return answer(request) is { } a ? a with { Model = "fake-slm", LatencyMs = 42 } : null;
    }

    public static FakeAssist Always(SlmResponse? response) => new(_ => response);

    public static SlmResponse Command(string action, string? controlId, JsonObject? args = null, double conf = 0.9) =>
        new("command", [new SlmStep(action, controlId, args ?? [])], null, [], conf);

    public static SlmResponse NotACommand() => new("not_a_command", [], null, [], 0.8);
}
