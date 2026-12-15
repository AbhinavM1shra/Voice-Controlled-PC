using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Block 7. Example B is covered in ExampleTests; these are the edges.</summary>
public class DictationEngineTests
{
    private static readonly DictationEngine Engine = new(Run.Data.Config);

    private static CleanResult Clean(string text, DictationStyle style = DictationStyle.Clean) =>
        Engine.Clean(text.Split(' ', StringSplitOptions.RemoveEmptyEntries), style);

    private static string Describe(RemovedSpan r) =>
        $"{ContractEnum.ToWire(r.Kind)}:{r.Text}:{r.WordIndex[0]}-{r.WordIndex[1]}";

    [Fact]
    public void I_have_no_idea_keeps_no()
    {
        var result = Clean("I have no idea");
        Assert.Equal("I have no idea.", result.Text);
        Assert.Empty(result.Removed);
        Assert.Empty(result.Highlight);
    }

    [Theory]
    [InlineData("tell John no Mary", "Tell John no Mary.")]          // names are not a closed class
    [InlineData("no I said Tuesday", "No I said Tuesday.")]          // nothing before the marker
    [InlineData("Tuesday no", "Tuesday no.")]                        // nothing after the marker
    [InlineData("Tuesday no March", "Tuesday no March.")]            // different classes
    [InlineData("it is fine na", "It is fine na.")]                  // "na" is not a filler
    public void Narrow_rules_leave_these_alone(string input, string expected)
    {
        var result = Clean(input);
        Assert.Equal(expected, result.Text);
        Assert.Empty(result.Removed);
    }

    [Fact]
    public void Fillers_go_one_entry_each()
    {
        var result = Clean("Um, I think er we agree hmm");
        Assert.Equal("I think we agree.", result.Text);
        Assert.Equal(["filler:Um,:0-0", "filler:er:3-3", "filler:hmm:6-6"], result.Removed.Select(Describe));
        Assert.All(result.Removed, r => Assert.Null(r.Conf));
    }

    [Theory]
    [InlineData("cut it to 5 mm please", "Cut it to 5 mm please.")]
    [InlineData("the gap is three mm wide", "The gap is three mm wide.")]
    [InlineData("we have 3 um options", "We have 3 um options.")]   // the cost: a real filler after a number stays
    [InlineData("um it is 5 mm", "It is 5 mm.")]                   // a filler elsewhere still goes
    public void A_filler_shaped_word_after_a_number_is_kept(string input, string expected)
    {
        Assert.Equal(expected, Clean(input).Text);
    }

    [Theory]
    [InlineData("meet tuesday no wednesday", "Meet Wednesday.")]
    [InlineData("see you on friday, then monday", "See you on Friday, then Monday.")]
    [InlineData("the launch is in january", "The launch is in January.")]
    [InlineData("on may 5 we may meet", "On May 5 we may meet.")]      // "may" only next to a number
    [InlineData("by 3 march they march", "By 3 March they march.")]
    public void Weekdays_and_months_get_a_capital(string input, string expected)
    {
        Assert.Equal(expected, Clean(input).Text);
    }

    [Fact]
    public void Verbatim_style_does_not_capitalise()
    {
        Assert.Equal("meet wednesday", Clean("meet wednesday", DictationStyle.Verbatim).Text);
    }

    [Fact]
    public void Held_out_fillers_go_too()
    {
        var result = Clean("ummmm thanks for the update");
        Assert.Equal("Thanks for the update.", result.Text);
        Assert.Equal(["filler:ummmm:0-0"], result.Removed.Select(Describe));

        Assert.Equal("I think so.", Clean("Uhhh, I think hmmmm so mmmm").Text);
    }

    [Fact]
    public void Mm_hmm_and_uh_huh_are_fillers()
    {
        // 15 Dec 2026 live run: a stray "Mm-hmm." was typed again and again.
        Assert.Equal("That works for me.", Clean("Mm-hmm, that works for me.").Text);
        Assert.Equal("", Clean("Mm-hmm.").Text);
        Assert.Equal("", Clean("Uh-huh.").Text);
        Assert.Equal("Okay.", Clean("mhm okay").Text);
        Assert.Equal("Mm-hmm, that works.", Clean("Mm-hmm, that works.", DictationStyle.Verbatim).Text);
    }

    [Theory]
    [InlineData("to err is human", "To err is human.")]   // in not_fillers
    [InlineData("hm okay", "Hm okay.")]                   // shorter than "hmm"
    [InlineData("m is a letter", "M is a letter.")]       // shorter than "mm"
    [InlineData("the summer", "The summer.")]             // only whole words
    public void Look_alikes_are_not_fillers(string input, string expected)
    {
        var result = Clean(input);
        Assert.Equal(expected, result.Text);
        Assert.Empty(result.Removed);
    }

    [Fact]
    public void Repeated_word_and_phrase()
    {
        Assert.Equal(["repeat:the:1-1"], Clean("the the report is ready").Removed.Select(Describe));
        Assert.Equal("The report is ready.", Clean("the the report is ready").Text);

        var phrase = Clean("we should uh we should go");
        Assert.Equal("We should go.", phrase.Text);
        Assert.Equal(["filler:uh:2-2", "repeat:we should:3-4"], phrase.Removed.Select(Describe));
    }

    [Fact]
    public void I_is_not_a_proper_noun()
    {
        Assert.Equal("I think so.", Clean("I I think so").Text);
    }

    [Theory]
    [InlineData("we met in Paris Paris", "We met in Paris Paris.")]    // proper noun
    [InlineData("it costs 3 3 dollars", "It costs 3 3 dollars.")]      // number
    [InlineData("it costs two two dollars", "It costs two two dollars.")]
    [InlineData("I do not not agree", "I do not not agree.")]          // negation
    public void Meaning_guard_blocks_repeat_removal_of_protected_words(string input, string expected)
    {
        var result = Clean(input);
        Assert.Equal(expected, result.Text);
        Assert.Empty(result.Removed);
    }

    [Theory]
    [InlineData("meet at 3 sorry 4", "Meet at 4.", "self_correction:3 sorry:2-3", 0.93)]
    [InlineData("the launch is in March i mean April", "The launch is in April.", "self_correction:March i mean:4-6", 0.95)]
    [InlineData("call at 3:30pm no 4pm", "Call at 4pm.", "self_correction:3:30pm no:2-3", 0.93)]
    [InlineData("move it to tuesday no wednesday", "Move it to Wednesday.", "self_correction:tuesday no:3-4", 0.93)]
    public void Self_corrections_within_a_closed_class(string input, string expected, string removed, double conf)
    {
        var result = Clean(input);
        Assert.Equal(expected, result.Text);
        var span = Assert.Single(result.Removed);
        Assert.Equal(removed, Describe(span));
        Assert.Equal(conf, span.Conf);
        Assert.Equal([span.Text], result.Highlight); // each deletes a number, proper noun or negation
    }

    [Fact]
    public void Chained_corrections_keep_the_last()
    {
        var result = Clean("let's meet Tuesday no Wednesday no Thursday");
        Assert.Equal("Let's meet Thursday.", result.Text);
        Assert.Equal(["self_correction:Tuesday no:2-3", "self_correction:Wednesday no:4-5"], result.Removed.Select(Describe));
    }

    [Fact]
    public void A_correction_below_the_minimum_confidence_cannot_delete_protected_words()
    {
        var unsure = Run.Data.Config with { CorrectionMarkers = [new CorrectionMarker(["no"], 0.8)] };
        var result = new DictationEngine(unsure).Clean(["move", "it", "to", "Tuesday", "no", "Wednesday"], DictationStyle.Clean);

        Assert.Equal("Move it to Tuesday no Wednesday.", result.Text);
        Assert.Empty(result.Removed);
        Assert.Empty(result.Highlight);
    }

    [Theory]
    [InlineData("hello. um how are you?", "Hello. How are you?")]
    [InlineData("thanks for that,", "Thanks for that.")]
    [InlineData("is it done!", "Is it done!")]
    public void Sentence_case_and_final_stop(string input, string expected)
    {
        Assert.Equal(expected, Clean(input).Text);
    }

    [Fact]
    public void Verbatim_style_types_exactly_what_was_said()
    {
        var result = Clean("um git commit uh dash m", DictationStyle.Verbatim);
        Assert.Equal("um git commit uh dash m", result.Text);
        Assert.Empty(result.Removed);
    }

    [Fact]
    public void Terminal_dictation_is_verbatim_and_formatted_for_a_terminal()
    {
        var run = new Run();
        var terminal = run.Screen.Current with
        {
            FocusedApp = new FocusedApp("WindowsTerminal.exe", "Windows Terminal", "PowerShell"),
            FocusedField = new FocusedField("Terminal input", "Edit", FieldKind.Terminal, false),
        };
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("um git status | 0.9");
        var (decision, intent) = run.Process(speech, terminal);

        Assert.Equal(DictationStyle.Verbatim, decision.DictationStyle);
        var args = IntentArgs.Read<DictationArgs>(intent!.Args);
        Assert.Equal("um git status", args.Text);
        Assert.Equal(FieldKind.Terminal, args.Format);
    }

    [Fact]
    public void Only_fillers_means_nothing_to_type()
    {
        var (decision, intent) = new Run().Say("um uh | 0.9");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal("", IntentArgs.Read<DictationArgs>(intent.Args).Text);
    }

    [Fact]
    public void Literal_drops_only_the_escape_word_then_cleans()
    {
        var (_, intent) = new Run(FakeApp.Word, ListState.Numbered).Say("literal um next item | 0.95");
        var args = IntentArgs.Read<DictationArgs>(intent!.Args);

        Assert.Equal("Next item.", args.Text);
        Assert.Equal(["escape_word:literal:0-0", "filler:um:1-1"], args.Removed.Select(Describe));
        Assert.Equal("literal um next item", args.Verbatim);
    }
}
