using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The pause rule inside one speech.final (partner architecture, worked example C): a command
/// phrase said alone between pauses runs as a command, the words around it are typed.
/// FakeSpeechSource's " / " is a 650 ms gap; pauses.command_pause_ms is 300.
/// </summary>
public class PauseSplitTests
{
    private static string Text(Intent? intent) => IntentArgs.Read<DictationArgs>(intent!.Args).Text;

    [Fact]
    public void Agenda_with_list_commands_between_pauses()
    {
        var results = new Run(FakeApp.Word).SayAll(
            "agenda for monday / start numbered list / review the budget / next item / book the uh the venue / exit list / we meet at ten | 0.95");

        Assert.Equal(
            [IntentAction.TypeText, IntentAction.ListStart, IntentAction.TypeText, IntentAction.ListNext,
             IntentAction.TypeText, IntentAction.ListEnd, IntentAction.TypeText],
            results.Select(r => r.Intent!.Action));
        // 13 Dec 2026: no automatic full stop before a command, and none on list items.
        Assert.Equal("Agenda for Monday", Text(results[0].Intent));
        Assert.Equal("Review the budget", Text(results[2].Intent));
        Assert.Equal("Book the venue", Text(results[4].Intent));
        Assert.Equal("We meet at 10.", Text(results[6].Intent));

        // "next item" was valid because the list started earlier in the same utterance.
        Assert.True(results[3].Decision.Checks.ValidInState);
        Assert.All(results, r => Assert.Equal(results[0].Decision.UtteranceId, r.Decision.UtteranceId));
        Assert.Equal(results.Count, results.Select(r => r.Intent!.IntentId).Distinct().Count());
    }

    [Fact]
    public void Removed_word_indices_point_into_the_whole_utterance()
    {
        var results = new Run(FakeApp.Word).SayAll("start numbered list / um book the venue | 0.95");

        var removed = Assert.Single(IntentArgs.Read<DictationArgs>(results[1].Intent!.Args).Removed);
        Assert.Equal("um", removed.Text);
        Assert.Equal([3, 3], removed.WordIndex); // words: start numbered list um book the venue
    }

    [Fact]
    public void Each_part_spans_its_own_words()
    {
        var results = new Run(FakeApp.Word).SayAll("hello there / new paragraph / how are you | 0.95");

        Assert.Equal(3, results.Count);
        Assert.True(results[0].Intent!.TEndMs <= results[1].Intent!.TStartMs);
        Assert.True(results[1].Intent!.TEndMs <= results[2].Intent!.TStartMs);
        Assert.Equal(IntentAction.NewParagraph, results[1].Intent!.Action);
    }

    [Fact]
    public void An_inline_command_needs_no_pause_since_13_Dec()
    {
        var results = new Run(FakeApp.Word).SayAll("we can start numbered list later / thanks | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.ListStart, IntentAction.TypeText], results.Select(r => r.Intent!.Action));
        Assert.Equal("We can", Text(results[0].Intent));
    }

    [Fact]
    public void Type_before_an_inline_command_types_it()
    {
        var results = new Run(FakeApp.Word).SayAll("we can type start numbered list later / thanks | 0.95");

        var only = Assert.Single(results);
        Assert.Equal("We can start numbered list later thanks.", Text(only.Intent));
    }

    [Fact]
    public void Pauses_without_a_command_stay_one_dictation()
    {
        var results = new Run().SayAll("i think / we should / meet on tuesday | 0.95");
        Assert.Equal("I think we should meet on Tuesday.", Text(Assert.Single(results).Intent));
    }

    [Fact]
    public void An_unsure_stretch_is_typed()
    {
        var results = new Run(FakeApp.Word).SayAll("hello / new:0.2 paragraph:0.25 / there | 0.95"); // below 0.30 even as an exact phrase
        Assert.Equal(IntentAction.TypeText, Assert.Single(results).Intent!.Action);
    }

    [Fact]
    public void A_whole_command_with_pauses_is_not_split()
    {
        var results = new Run().SayAll("click / send | 0.95");
        var only = Assert.Single(results);
        Assert.Equal(IntentAction.Invoke, only.Intent!.Action);
    }

    [Fact]
    public void Escaped_utterances_are_never_split()
    {
        var results = new Run(FakeApp.Word).SayAll("literal hello / new paragraph / there | 0.95");
        Assert.Equal("Hello new paragraph there.", Text(Assert.Single(results).Intent));
    }

    [Fact]
    public void Process_alone_does_not_split()
    {
        var (decision, intent) = new Run(FakeApp.Word).Say("hello there / new paragraph / how are you | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal("Hello there new paragraph how are you.", Text(intent));
    }

    [Fact]
    public void The_service_raises_every_part()
    {
        var clock = new Contracts.Examples.ScriptedClock(10_000);
        var speech = new FakeSpeechSource(clock);
        var screen = new FakeScreenModel(clock, FakeApp.Word);
        using var service = new UnderstandService(speech, screen, new UnderstandPipeline(Run.Data, clock));
        var actions = new List<IntentAction>();
        service.OnResult += (_, intent) => actions.Add(intent!.Action);

        speech.Emit("hello there / new paragraph / how are you | 0.95");
        Assert.Equal([IntentAction.TypeText, IntentAction.NewParagraph, IntentAction.TypeText], actions);
    }
}
