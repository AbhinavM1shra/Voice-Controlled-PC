using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;
using Xunit.Abstractions;

namespace Assistant.Understand.Tests;

/// <summary>
/// data/bench.yaml end to end against the real SLM runtime in understand.yaml. With no runtime
/// reachable (no OpenVINO Model Server or Foundry Local running) it returns early and says so: the
/// unit tests cover 6b with a fake model.
/// </summary>
public class BenchIntegrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Bench_runs_end_to_end_when_an_slm_is_reachable()
    {
        var assist = LanguageAssist.Create(Run.Data.Config.Slm);
        if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
        if (!assist.IsAvailable)
        {
            output.WriteLine($"SKIPPED: no SLM reachable ({(assist is IDescribeAssist d ? d.Describe() : "none")}).");
            return;
        }

        var summary = await Bench.RunAsync(Run.Data, assist, Bench.Load(Bench.DefaultFile),
            onResult: r => output.WriteLine(Bench.Describe(r)));
        foreach (var line in Bench.Report(summary)) output.WriteLine(line);

        // Model quality varies; what must always hold is that the SLM is never asked when it shouldn't be.
        Assert.All(summary.Results.Where(r => r.Row.Escalated == false), r => Assert.False(r.Escalated, r.Row.Say));
    }
}
