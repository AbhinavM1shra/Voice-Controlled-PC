using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Phase 1 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026), act.check_keys (off by default):
/// press_keys reads the window in front, its title, the focused control and its value, and the
/// clipboard before and after. A change marks the step checked; no change leaves it unchecked,
/// never failed (many chords change nothing that can be read).
/// </summary>
public class KeyChecksTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static Intent Keys(params string[] keys) =>
        Intents.Command(IntentAction.PressKeys, args: new JsonObject { ["keys"] = new JsonArray([.. keys.Select(k => JsonValue.Create(k))]) });

    private static Task<Execution.ActOutcome> Run(FakePlatform fake, bool check, Intent intent) =>
        new PressKeysHandler(fake.Platform with { CheckKeys = check }).ExecuteAsync(fake.Context(intent), CancellationToken.None).WaitAsync(Wait);

    [Fact]
    public async Task A_chord_whose_effect_shows_is_checked()
    {
        var fake = new FakePlatform();
        fake.Input.OnPress = _ => fake.Windows.Clipboard++;
        var outcome = await Run(fake, check: true, Keys("ctrl", "c"));
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
    }

    [Fact]
    public async Task A_chord_with_no_visible_effect_stays_unchecked_not_failed()
    {
        var fake = new FakePlatform();
        var outcome = await Run(fake, check: true, Keys("ctrl", "s"));
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Null(outcome.Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Showing_the_desktop_is_checked_and_fails_when_the_windows_stay(bool works)
    {
        var fake = new FakePlatform();
        Assert.NotEmpty(fake.Windows.Windows);
        fake.Input.OnPress = _ =>
        {
            if (works) foreach (var w in fake.Windows.TopLevelWindows()) fake.Windows.Minimized.Add(w.Handle);
        };
        var outcome = await Run(fake, check: false, Keys("win", "d"));
        Assert.Equal(works, outcome.Verified);
    }

    [Fact]
    public async Task With_the_switch_off_nothing_is_read()
    {
        var fake = new FakePlatform();
        fake.Input.OnPress = _ => fake.Windows.Clipboard++;
        var outcome = await Run(fake, check: false, Keys("ctrl", "c"));
        Assert.Null(outcome.Verified);
    }
}
