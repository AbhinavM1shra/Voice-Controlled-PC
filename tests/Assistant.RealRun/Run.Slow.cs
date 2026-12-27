namespace Assistant.RealRun;

/// <summary>Short texts in a box that handles its keys slowly (27 Dec 2026, Notepad with the language model loaded): right letters, and "scratch that" after them.</summary>
internal sealed partial class Run
{
    private static readonly string[] Short = ["See you on Friday.", "Good morning.", "Thank you very much.", "The train is late."];

    private async Task<string?> SlowBox(int number)
    {
        var way = number % 2 == 1 ? "slow 150" : "late 150";
        await DictationModeAsync();
        window.Do(way);
        // First as it was typed until now, to see that this box is like the one that went wrong.
        hands.TypeBlind("hello");
        await Task.Delay(1500);
        _steps.Add($"{way}, as before: \"{window.Text}\"");
        var asBefore = window.Text;
        window.Do("clear");
        await Task.Delay(300);
        Begin();
        var words = Short[(number - 1) % Short.Length];
        await SayAsync(words);
        if (Same(words, "typed") is { } wrong) return wrong;
        await SayAsync("scratch that");
        if (window.Text.Length > 0) return $"after \"scratch that\": \"{window.Text}\"";
        return asBefore == "hello" ? "this box did not go wrong before, so it shows nothing" : NoClicks();
    }
}
