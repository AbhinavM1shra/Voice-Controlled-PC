using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Routing;
using Assistant.Understand.Tests.Support;
using Xunit.Abstractions;

namespace Assistant.Understand.Tests;

/// <summary>
/// Tolerant command matching (understand.yaml matching, 15 Dec 2026): a command said in other words
/// runs without a pattern per wording (layer 1); one close to a command asks first (layer 2); a yes
/// teaches the wording (personal phrases).
/// </summary>
public class TolerantMatchingTests(ITestOutputHelper output)
{
    private static IReadOnlyList<IntentAction> Actions(IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results) =>
        results.Select(r => r.Intent!.Action).ToList();

    private static string? Arg(Intent intent, string name) => intent.Args[name]?.ToString();

    // ---- layer 1 -------------------------------------------------------------------------------

    [Theory]
    [InlineData("Begin a bulleted list. | 0.95", IntentAction.ListStart, "bullet")]
    [InlineData("Create a numbered list. | 0.95", IntentAction.ListStart, "numbered")]
    [InlineData("Start a list. | 0.95", IntentAction.ListStart, "bullet")]
    [InlineData("start a numbering list | 0.95", IntentAction.ListStart, "numbered")]
    [InlineData("Please start a new paragraph. | 0.95", IntentAction.NewParagraph, null)]
    [InlineData("Make a new line. | 0.95", IntentAction.NewLine, null)]
    public void A_command_in_other_words_runs(string line, IntentAction action, string? listType)
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll(line));

        Assert.Equal(Mode.Command, only.Decision.Mode);
        Assert.Equal(action, only.Intent!.Action);
        Assert.Null(only.Intent.Args[UnderstandPipeline.TypeOrDoArg]); // runs, no question
        if (listType is not null) Assert.Equal(listType, Arg(only.Intent, "list_type"));
    }

    [Theory]
    [InlineData("Finish the list. | 0.95")]
    [InlineData("stop the numbered list | 0.95")]
    public void Ending_a_list_in_other_words(string line)
    {
        var only = Assert.Single(new Run(FakeApp.Word, ListState.Numbered).SayAll(line));

        Assert.Equal(IntentAction.ListEnd, only.Intent!.Action);
    }

    [Fact]
    public void Its_own_sentence_inside_a_dictation_runs()
    {
        var results = new Run(FakeApp.Word).SayAll("Groceries. Begin a numbered list. Milk. | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.ListStart, IntentAction.TypeText], Actions(results));
        Assert.Equal("numbered", Arg(results[1].Intent!, "list_type"));
    }

    [Fact]
    public void A_window_command_as_its_own_sentence_is_still_typed()
    {
        // Between sentences only commands on the text field run; closing an app needs real pauses.
        var results = new Run(FakeApp.Word).SayAll("Thanks. Close notepad. Bye. | 0.95");

        Assert.All(results, r => Assert.Equal(IntentAction.TypeText, r.Intent!.Action));
    }

    [Theory]
    [InlineData("Let's start a list of names. | 0.95")]
    [InlineData("lets start a list of ideas | 0.95")]
    [InlineData("I made a numbered list yesterday. | 0.95")]
    [InlineData("a bulleted list is easier to read | 0.95")]
    [InlineData("send me the numbered list please | 0.95")]
    [InlineData("Let's begin the meeting. | 0.95")]
    [InlineData("The end. | 0.95")]
    public void Prose_stays_text(string line)
    {
        var results = new Run(FakeApp.Word).SayAll(line);

        Assert.All(results, r =>
        {
            Assert.Equal(IntentAction.TypeText, r.Intent!.Action);
            Assert.Null(r.Intent.Args[UnderstandPipeline.TypeOrDoArg]);
        });
    }

    [Fact]
    public void The_exact_grammar_still_wins()
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll("start numbered list | 0.95"));

        Assert.Equal(IntentAction.ListStart, only.Intent!.Action);
        Assert.True(only.Decision.Checks.SaidAlone);
        Assert.Null(only.Intent.Args[UnderstandPipeline.TypeOrDoArg]);
    }

    [Fact]
    public void No_two_commands_of_the_real_data_read_the_same()
    {
        var tolerant = new ModeRouter(Run.Data.Config, Run.Data.Commands).Tolerant!;
        foreach (var c in tolerant.Collisions) output.WriteLine($"collision: {c.CommandA} '{c.PatternA}' = {c.CommandB} '{c.PatternB}' ({c.Canonical})");
        // Listed in the report of 15 Dec 2026; a new one should be looked at, not silently accepted.
        Assert.All(tolerant.Collisions, c => Assert.Contains((c.CommandA, c.CommandB), KnownCollisions));
    }

    /// <summary>Pairs the collision check takes out of tolerant matching today (they still match as written).</summary>
    private static readonly HashSet<(string, string)> KnownCollisions = [];

    // ---- the collision check -------------------------------------------------------------------

    private const string Clashing = """
        - id: pause_listening
          patterns: ["stop listening"]
          action: set_mode
          args: { mode: sleep }
          valid_states: [any]
        - id: end_listening_session
          patterns: ["end listening"]
          action: set_mode
          args: { mode: off }
          valid_states: [any]
        - id: list_end
          patterns: ["end list"]
          action: list_end
          target: focused_field
          valid_states: [bullet, numbered]
        """;

    [Fact]
    public void Two_commands_that_read_the_same_never_match_tolerantly()
    {
        var catalog = CommandCatalog.Parse(Clashing);
        var tolerant = new TolerantMatcher(Run.Data.Config.Matching, catalog.Commands);

        var clash = Assert.Single(tolerant.Collisions);
        Assert.Equal(("pause_listening", "end_listening_session"), (clash.CommandA, clash.CommandB));

        // "finish listening" would read as both: neither runs.
        IReadOnlyList<PhraseMatch> Exact(IReadOnlyList<Text.NormToken> t, CommandDef c) => PhraseMatcher.FindAll(t, [c], new HashSet<string>());
        Assert.Null(tolerant.Match(Tokens("finish listening"), catalog.Commands.ToList(), ListState.None, Exact));
        // "finish the list" has one reading: it runs.
        Assert.Equal("list_end", tolerant.Match(Tokens("finish the list"), catalog.Commands.ToList(), ListState.Bullet, Exact)!.Match.Command.Id);
        // A learned wording that reads like another command is refused.
        Assert.False(tolerant.Learn("stop listening", "end_listening_session"));
        Assert.False(tolerant.Learn("end list", "pause_listening"));
    }

    private static List<Text.NormToken> Tokens(string words) =>
        Text.TextNorm.Parts(words).Select((w, i) => new Text.NormToken(w, i)).ToList();

    // ---- layer 2 and learning ------------------------------------------------------------------

    [Fact]
    public void Close_to_a_command_asks_first()
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll("start a new numbered list | 0.95"));

        Assert.Equal(IntentAction.ListStart, only.Intent!.Action);
        Assert.Equal("true", Arg(only.Intent, UnderstandPipeline.TypeOrDoArg)); // Block 9: "Do that, or type it?"
        Assert.Equal("start new number list", Arg(only.Intent, UnderstandPipeline.LearnPhraseArg));
        Assert.Equal("list_start_numbered", Arg(only.Intent, UnderstandPipeline.LearnCommandArg));
    }

    [Theory]
    [InlineData("start a new numbered list for the shopping tomorrow | 0.95")] // too many extra words
    [InlineData("scroll down three now | 0.95")]                              // not a text-field command
    public void Too_far_from_a_command_is_typed(string line)
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll(line));

        Assert.Equal(Mode.Dictation, only.Decision.Mode);
    }

    [Fact]
    public void After_a_yes_the_wording_runs_without_asking()
    {
        var asked = Assert.Single(new Run(FakeApp.Word).SayAll("start a new numbered list | 0.95")).Intent!;
        var run = new Run(FakeApp.Word);
        Assert.True(run.Pipeline.Learn(asked));

        var again = Assert.Single(run.SayAll("Start a new numbered list. | 0.95"));
        Assert.Equal(IntentAction.ListStart, again.Intent!.Action);
        Assert.Null(again.Intent.Args[UnderstandPipeline.TypeOrDoArg]);
    }

    [Fact]
    public async Task Learned_wordings_are_saved_and_loaded_from_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"personal_phrases_{Guid.NewGuid():N}.tsv");
        try
        {
            var saved = new PersonalPhrases(path);
            var first = new UnderstandPipeline(Run.Data, new Contracts.Examples.ScriptedClock(10_000), phrases: saved);
            var asked = Assert.Single(new Run(FakeApp.Word).SayAll("start a new numbered list | 0.95")).Intent!;
            Assert.True(first.Learn(asked));
            await saved.Saved;
            Assert.Equal(["start new number list\tlist_start_numbered"], File.ReadAllLines(path));

            var later = new Run(FakeApp.Word, data: null);
            var loaded = new UnderstandPipeline(Run.Data, new Contracts.Examples.ScriptedClock(10_000), phrases: new PersonalPhrases(path));
            var (decision, intent) = loaded.ProcessAll(
                new FakeSpeechSource(new Contracts.Examples.ScriptedClock(10_000), 1).Parse("start a new numbered list | 0.95"),
                later.Screen.Current).Single();
            Assert.Equal(Mode.Command, decision.Mode);
            Assert.Null(intent!.Args[UnderstandPipeline.TypeOrDoArg]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Stage 4 of the new UI: a phrase removed on the page is no command any more, while it runs.</summary>
    [Fact]
    public void A_removed_phrase_is_asked_about_again()
    {
        var phrases = new PersonalPhrases(null);
        phrases.Save("start new number list", "list_start_numbered");
        var (kept, removed) = (Pipeline(), Pipeline());
        Assert.Null(Say(kept).Args[UnderstandPipeline.TypeOrDoArg]);
        Assert.True(phrases.Remove("Start new number list"));
        Assert.False(phrases.Remove("start new number list"));
        Assert.NotNull(Say(removed).Args[UnderstandPipeline.TypeOrDoArg]);
        var added = Pipeline();
        phrases.Save("start new number list", "list_start_numbered");
        Assert.Null(Say(added).Args[UnderstandPipeline.TypeOrDoArg]);

        // One for each sentence: a list that was started changes what the next one means.
        UnderstandPipeline Pipeline() => new(Run.Data, new Contracts.Examples.ScriptedClock(10_000), phrases: phrases);
        Intent Say(UnderstandPipeline pipeline) => pipeline.ProcessAll(new FakeSpeechSource(new Contracts.Examples.ScriptedClock(10_000), 1).Parse("start a new numbered list | 0.95"), new Run(FakeApp.Word).Screen.Current).Single().intent!;
    }
}
