using Assistant.Understand.Assist;

namespace Assistant.Understand.Tests.Support;

/// <summary>A scripted SLM: answers from a function, counts calls, can be slow or unavailable.</summary>
public sealed class FakeAssist(Func<SlmRequest, SlmAnswer?> answer) : ILanguageAssist
{
    public bool IsAvailable { get; set; } = true;

    public string Model => "fake-slm";

    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public List<SlmRequest> Calls { get; } = [];

    public async Task<SlmAnswer?> InterpretCommandAsync(SlmRequest request, CancellationToken ct)
    {
        Calls.Add(request);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        return answer(request) is { } a ? a with { Model = "fake-slm", LatencyMs = 42 } : null;
    }

    public static FakeAssist Always(SlmAnswer? response) => new(_ => response);

    /// <summary>Answers by menu label ("click Send"), whatever number it has on this screen.</summary>
    public static FakeAssist Picking(string result, params string[] labels) => Picking(result, 0.9, null, null, labels);

    public static FakeAssist Picking(string result, double conf, string? app, int? amount, params string[] labels) =>
        new(request => new SlmAnswer(result, [.. labels.Select(l => Number(request, l))], app, amount, conf));

    public static int Number(SlmRequest request, string label) =>
        request.Menu.FirstOrDefault(i => i.Label == label)?.Number
        ?? throw new InvalidOperationException($"\"{label}\" is not on the menu: {string.Join(", ", request.Menu.Select(i => i.Label))}");

    public static FakeAssist Command(string label) => Picking("command", label);

    public static SlmAnswer NotACommand() => new("not_a_command", [], null, null, 0.8);
}
