using Assistant.App.Engine;
using Assistant.Bar;

namespace Assistant.RealRun;

/// <summary>Longer requests, with a stand-in for the language model (27 Dec 2026): off the bar says so, on the model's steps are really done.</summary>
internal sealed partial class Run
{
    public required VoiceSettings Settings { get; init; }

    /// <summary>What the stand-in model answers: it hears a sentence that no command covers, and knows one button and one box.</summary>
    public static string Steps(string said) => said.Contains("bold", StringComparison.OrdinalIgnoreCase) ? "click Bold" : "";

    private async Task<string?> LongerRequest(int number)
    {
        // In other words each time, and none of them a command.
        string[] ways = ["could you make this look bold for me please", "I would really like to have this bold now", "it would be nice if the text was bold"];
        var words = ways[(number - 1) % ways.Length];
        await SayAsync("command mode");
        Use(false);
        await UntilAsync(() => Longer == LongerRequests.Off, 10, "longer requests to be off");
        Begin();
        await SayAsync(words);
        if (NoClicks() is { } early) return $"while they are off: {early}";
        var small = Small();
        _steps.Add($"off: \"{small}\"");
        if (!small.Contains("Longer requests are off", StringComparison.Ordinal)) return "the bar does not say that longer requests are off";
        Use(true);
        await UntilAsync(() => Longer == LongerRequests.Work, 20, "the stand-in model to answer");
        Begin();
        await SayAsync(words);
        return Clicked("Bold");

        void Use(bool on) => voice.Use(Settings with { LongerRequests = on }, "the real run");
    }

    private LongerRequests Longer => Bar.Ask(c => c.Facts.Longer);

    private string Small() => Bar.Ask(c => BarTable.Look(c.State, c.Facts).Small);
}
