using Assistant.Understand.Assist;

namespace Assistant.Understand.Tests.Support;

/// <summary>A scripted SLM: answers from a function, counts calls, can be slow or unavailable.</summary>
public sealed class FakeAssist(Func<SlmRequest, SlmReply?> answer) : ILanguageAssist
{
    public bool IsAvailable { get; set; } = true;

    public string Model => "fake-slm";

    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    /// <summary>Every request, prewarms included.</summary>
    public List<SlmRequest> Calls { get; } = [];

    /// <summary>The requests that asked something (not prewarms).</summary>
    public IReadOnlyList<SlmRequest> Asks => [.. Calls.Where(c => c.Ask != SlmAsk.Prewarm)];

    public async Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct)
    {
        lock (Calls) Calls.Add(request);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        if (request.Ask == SlmAsk.Prewarm) return new SlmReply("", null);
        return answer(request) is { } a ? a with { Model = "fake-slm", LatencyMs = 42 } : null;
    }

    /// <summary>Always this text, with this probability.</summary>
    public static FakeAssist Saying(string text, double? probability = 0.9) => new(_ => new SlmReply(text, probability));

    /// <summary>Picks the menu item with this label ("click Send"), whatever its number on this screen; names <paramref name="app"/> if asked.</summary>
    public static FakeAssist Picking(string label, double probability = 0.9, string? app = null) =>
        new(request => request.Ask == SlmAsk.AppName
            ? (app is null ? null : new SlmReply(app, 0.9))
            : new SlmReply(Number(request, label).ToString(), probability));

    /// <summary>
    /// The item's number on this request's menu. On Block 6b's first, short menu (the commands
    /// alone) an item that is not there is 0, as the model answers; on the full menu it is a test error.
    /// </summary>
    public static int Number(SlmRequest request, string label) =>
        request.Menu.FirstOrDefault(i => i.Label == label)?.Number
        ?? (request.Ask == SlmAsk.PickCommand ? 0
            : throw new InvalidOperationException($"\"{label}\" is not on the menu: {string.Join(", ", request.Menu.Select(i => i.Label))}"));

    public static FakeAssist NotACommand() => Saying("0");
}
