using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>"type that again" and the dictation history (20 Dec 2026).</summary>
public sealed class TypeAgainTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid():N}.jsonl");

    public void Dispose() => File.Delete(_file);

    private static string? Text(Intent? intent) => intent?.Args["text"]?.GetValue<string>();

    private static async Task<Intent?> Say(Run run, string words) => (await run.SayAsync(words)).Intent;

    [Theory]
    [InlineData("type that again")]
    [InlineData("paste that again")]
    [InlineData("paste last dictation")]
    public async Task The_last_dictation_is_typed_as_it_was(string said)
    {
        var run = new Run();
        await Say(run, "um thanks for the the update | 0.95");

        var again = await Say(run, $"{said} | 0.95");

        Assert.Equal(IntentKind.Dictation, again!.Kind);
        Assert.Equal(IntentAction.TypeText, again.Action);
        Assert.Equal("Thanks for the update.", Text(again));
        Assert.Equal(RecoveryCommands.TypeAgain, again.Args["recovery"]!.GetValue<string>());
        Assert.Single(run.Pipeline.History.Entries); // typing it again is not another dictation
    }

    [Fact]
    public async Task A_command_in_between_does_not_matter()
    {
        var run = new Run();
        await Say(run, "thanks for the update | 0.95");
        await Say(run, "select all | 0.95");

        Assert.Equal("Thanks for the update.", Text(await Say(run, "type that again | 0.95")));
    }

    [Fact]
    public async Task Scratch_that_takes_it_away_again()
    {
        var run = new Run();
        await Say(run, "thanks for the update | 0.95");
        var again = await Say(run, "type that again | 0.95");

        var scratch = await Say(run, "scratch that | 0.95");

        Assert.Equal(IntentAction.Delete, scratch!.Action);
        Assert.Equal(again!.IntentId, scratch.Args["intent_id"]!.GetValue<int>());
    }

    [Fact]
    public async Task With_nothing_dictated_nothing_is_typed()
    {
        var none = await Say(new Run(), "type that again | 0.95");
        Assert.Equal(IntentKind.None, none!.Kind);
    }

    [Fact]
    public void The_oldest_go_first()
    {
        var history = new DictationHistory(2);
        foreach (var t in new[] { "one", "two", "three" }) history.Add("Notepad", t);
        Assert.Equal(["three", "two"], history.Entries.Select(e => e.Text));
    }

    [Fact]
    public void Off_keeps_nothing()
    {
        var history = new DictationHistory(0);
        history.Add("Notepad", "one");
        Assert.Null(history.Last);
    }

    [Fact]
    public void On_disk_only_when_asked_and_only_for_so_many_days()
    {
        var old = new HistoryEntry(DateTimeOffset.UtcNow.AddDays(-8), "Notepad", "old words");
        File.WriteAllLines(_file, [System.Text.Json.JsonSerializer.Serialize(old), "{ cut short"]);

        var history = new DictationHistory(5, _file, days: 7);
        Assert.Empty(history.Entries);
        Assert.False(File.Exists(_file)); // nothing left to keep

        history.Add("Notepad", "new words");
        Assert.Equal("new words", new DictationHistory(5, _file).Last!.Text);
        history.Clear();
        Assert.False(File.Exists(_file));
    }
}
