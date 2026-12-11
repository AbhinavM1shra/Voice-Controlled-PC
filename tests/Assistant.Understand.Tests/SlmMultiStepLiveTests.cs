using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;
using Xunit.Abstractions;

namespace Assistant.Understand.Tests;

/// <summary>
/// The multi-step requests of the 10 Dec field run against the real SLM in understand.yaml, on the
/// harness's Outlook screen (Word for a second round). Prints what each request becomes; with no
/// model reachable it returns early and says so. Model answers vary, so it asserts only that every
/// intent is valid and that each request gave at least one step.
/// </summary>
public class SlmMultiStepLiveTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("maximize chrome")]
    [InlineData("minimize chrome then maximize chrome")]
    [InlineData("close notepad for me")]
    [InlineData("switch to word and make it bold")]
    [InlineData("hop over to word and go down a bit")]
    public async Task Multi_step_requests_become_steps_when_an_slm_is_reachable(string words)
    {
        var assist = LanguageAssist.Create(Run.Data.Config.Slm);
        if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
        if (!assist.IsAvailable || !assist.SupportsTools)
        {
            output.WriteLine("SKIPPED: no tool-calling SLM reachable.");
            return;
        }
        var run = new Run(assist: assist, data: Run.ToolCallsData);
        run.Screen.SetFieldFocused(false);
        run.Pipeline.Escalation.Log += line => output.WriteLine("  " + line);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{words} | 0.9");
        var results = await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current);
        var steps = results.Select(r => r.intent!).Where(i => i.Kind == IntentKind.Command).ToList();
        foreach (var step in steps) ContractSchema.AssertValid(step);
        output.WriteLine($"\"{words}\" -> {string.Join(", then ", steps.Select(Show))}");

        if (steps.LastOrDefault() is { } last && run.Pipeline.Escalation.Continues(last.IntentId))
        {
            var word = new FakeScreenModel(new ScriptedClock(9_500), FakeApp.Word).Current;
            var next = await run.Pipeline.ContinueAsync(last.IntentId, word);
            foreach (var step in next) ContractSchema.AssertValid(step);
            output.WriteLine($"  then in Word -> {(next.Count == 0 ? "(nothing)" : string.Join(", then ", next.Select(Show)))}");
            steps.AddRange(next);
        }
        Assert.NotEmpty(steps);
    }

    private static string Show(Intent i) =>
        ContractEnum.ToWire(i.Action) + (i.Args["app"] is { } app ? $" {app}" : "") + (i.Target is { } t ? $" \"{t.Name}\"" : "");
}
