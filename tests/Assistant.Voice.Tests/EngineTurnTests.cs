namespace Assistant.Voice.Tests;

/// <summary>Stage 3, step 2: the app and the voice console don't run together. Each test has its own name, so it doesn't meet a program that runs.</summary>
public class EngineTurnTests
{
    private readonly string _name = "test-" + Guid.NewGuid().ToString("N");

    [Theory]
    [InlineData(EngineProgram.App, EngineProgram.Console)]
    [InlineData(EngineProgram.Console, EngineProgram.App)]
    public void The_second_of_the_two_is_told_no_until_the_first_has_ended(EngineProgram first, EngineProgram second)
    {
        using var one = new EngineTurn(first, _name);
        using var two = new EngineTurn(second, _name);
        Assert.True(one.Take());
        Assert.False(two.Take());
        Assert.True(two.OtherRuns);
        Assert.True(one.Take()); // it still has it

        one.Dispose();
        Assert.True(two.Take());
        Assert.False(two.OtherRuns);
    }

    [Fact]
    public void Two_consoles_run_together_as_before()
    {
        using var one = new EngineTurn(EngineProgram.Console, _name);
        using var two = new EngineTurn(EngineProgram.Console, _name);
        Assert.True(one.Take());
        Assert.True(two.Take());
        // The app has to wait for both.
        one.Dispose();
        using var app = new EngineTurn(EngineProgram.App, _name);
        Assert.False(app.Take());
        two.Dispose();
        Assert.True(app.Take());
    }

    [Fact]
    public void A_new_copy_of_the_app_waits_for_the_one_that_stops()
    {
        using var stopping = new EngineTurn(EngineProgram.App, _name);
        using var next = new EngineTurn(EngineProgram.App, _name);
        Assert.True(stopping.Take());
        Assert.False(next.Take());
        Assert.False(next.OtherRuns); // no console: only wait
        stopping.Dispose();
        Assert.True(next.Take());
    }

    [Fact]
    public async Task When_both_start_in_the_same_moment_one_of_them_runs()
    {
        for (var i = 0; i < 50; i++)
        {
            using var app = new EngineTurn(EngineProgram.App, $"{_name}-{i}");
            using var console = new EngineTurn(EngineProgram.Console, $"{_name}-{i}");
            var took = await Task.WhenAll(Task.Run(app.Take), Task.Run(console.Take));
            Assert.Single(took, t => t);
        }
    }
}
