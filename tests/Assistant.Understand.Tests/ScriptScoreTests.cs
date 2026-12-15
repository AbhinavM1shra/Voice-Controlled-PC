using Assistant.Contracts;
using Assistant.Understand.Feedback;

namespace Assistant.Understand.Tests;

/// <summary>
/// Feedback experiment, round 2, step 1 (15 Dec 2026): script lines scored against the known answer. The same
/// cases as tools/feedback-report/test_score_script.py, and the same score-cases.tsv, so the console and the
/// tool agree.
/// </summary>
public class ScriptScoreTests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) return dir.FullName;
        }
        throw new InvalidOperationException("Assistant.slnx not found above the test folder.");
    }

    private static FeedbackUtterance Utterance(int id, string[] heard, params (string Text, int[] Heard, Doubt Doubt, double Conf)[] typed) => new()
    {
        TMs = 1000, Session = "s", UtteranceId = id, IntentId = id, App = new FeedbackApp("notepad", "Notepad"), EndReason = EndReason.Silence,
        Confidence = 0.9, Heard = heard.Select(w => new FeedbackHeardWord(w, 0.9, false)).ToList(),
        TypedText = string.Join(" ", typed.Select(t => t.Text)),
        Typed = typed.Select(t => new FeedbackTypedWord(t.Text, t.Heard, t.Conf, t.Doubt, false)).ToList(), Dropped = [],
        BoostedText = null, UnboostedText = null, UnboostedMs = null, Status = ActionStatus.Done,
    };

    /// <summary>Each heard word typed as itself.</summary>
    private static FeedbackUtterance Plain(int id, params string[] heard) =>
        Utterance(id, heard, heard.Select((w, k) => (w, new[] { k }, Doubt.None, 1.0)).ToArray());

    private static readonly ScriptLine[] Script =
    [
        new("A1", "", "Rahul will join the call at 7:45."),
        new("A2", "", "Call me on 9845007136."),
        new("A3", "", "Noted."),
    ];

    public static TheoryData<string, string, bool> SharedCases()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var row in File.ReadAllLines(Path.Combine(Root(), "tools", "feedback-report", "score-cases.tsv")).Skip(1).Where(r => r.Length > 0))
        {
            var c = row.Split('\t');
            data.Add(c[0], c[1], c[2] == "true");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void Words_that_say_the_same_thing_compare_equal(string a, string b, bool same) =>
        Assert.True((ScriptWords.Said(ScriptWords.Words(a)) == ScriptWords.Said(ScriptWords.Words(b))) == same,
            $"{ScriptWords.Said(ScriptWords.Words(a))} | {ScriptWords.Said(ScriptWords.Words(b))}");

    [Fact]
    public void Case_and_punctuation_go_but_number_marks_stay()
    {
        Assert.Equal(["the", "flat", "costs", "₹1,20,00,000"], ScriptWords.Words("The flat costs ₹1,20,00,000."));
        Assert.Equal(["at", "7:45", "5%", "and", "2.5", "lakh"], ScriptWords.Words("At 7:45, 5% and 2.5 lakh."));
        Assert.Equal(["lets", "go", "now"], ScriptWords.Words("Let's go, now!"));
    }

    [Fact]
    public void Hearing_and_formatting_errors_are_told_apart()
    {
        var lines = ScriptScore.Score(Script,
        [
            Plain(1, "Rahu", "will", "join", "the", "call", "at", "quarter", "to", "eight."),
            Utterance(2, ["Call", "me", "on", "9845007136."],
                ("Call", [0], Doubt.None, 1), ("me", [1], Doubt.None, 1), ("on", [2], Doubt.None, 1), ("9,845,007,136.", [3], Doubt.Yellow, 0.6)),
        ]);
        Assert.Equal(["A1", "A2"], lines.Select(l => l.Id));
        Assert.Equal(
            ["A1 Rahul / Rahu hearing", "A1 7:45. / quarter to eight. formatting", "A2 9845007136. / 9,845,007,136. formatting"],
            lines.SelectMany(l => l.Errors).Select(e => $"{e.Line} {string.Join(' ', e.Expected)} / {string.Join(' ', e.Typed.Select(w => w.Text))} {e.Kind}"));
        Assert.Equal(new ScriptTotals(2, 11, 3, 1, 2, 0, 0), ScriptScore.Totals(lines));
        Assert.Equal("script lines: 2 found, 11 expected words, 3 error(s): 1 hearing, 2 formatting, 0 unknown; misheard words colored: 0 of 1",
            ScriptScore.Totals(lines).Line());
    }

    [Fact]
    public void A_line_split_over_two_presses_is_found()
    {
        var lines = ScriptScore.Score(Script,
        [
            Plain(1, "Call", "me"),
            Utterance(2, ["on", "um", "9845007136."], ("on", [0], Doubt.None, 1), ("9845007136.", [2], Doubt.None, 1)),
        ]);
        Assert.Equal("A2", Assert.Single(lines).Id);
        Assert.Empty(lines[0].Errors);
    }

    [Fact]
    public void A_word_heard_but_not_typed_is_formatting()
    {
        var lines = ScriptScore.Score(Script,
            [Utterance(1, ["Call", "me", "on", "9845007136."], ("Call", [0], Doubt.None, 1), ("me", [1], Doubt.None, 1), ("9845007136.", [3], Doubt.None, 1))]);
        var error = Assert.Single(lines[0].Errors);
        Assert.Equal(("formatting", "on"), (error.Kind, Assert.Single(error.Expected)));
    }

    [Fact]
    public void A_colored_misheard_word_is_counted()
    {
        string[] heard = ["Call", "me", "on", "9845007137."];
        var lines = ScriptScore.Score(Script, [Utterance(1, heard, heard.Select((w, k) => (w, new[] { k }, k == 3 ? Doubt.Red : Doubt.None, 0.3)).ToArray())]);
        var totals = ScriptScore.Totals(lines);
        Assert.Equal((1, 1), (totals.Hearing, totals.HearingColored));
    }

    [Fact]
    public void Lines_too_unlike_the_script_are_not_found()
    {
        Assert.Empty(ScriptScore.Score(Script, [Utterance(1, ["Noded."], ("Noded.", [0], Doubt.Red, 0.3))]));
        Assert.Empty(ScriptScore.Score(Script, [Plain(1, "Hello", "there.")]));
    }

    [Fact]
    public void Dictations_without_a_typed_map_are_unknown()
    {
        var u = Plain(1, "Rahu") with { Typed = null, TypedText = "Rahu will join the call at 7:45." };
        Assert.Equal(["unknown"], ScriptScore.Score(Script, [u])[0].Errors.Select(e => e.Kind));
    }

    [Fact]
    public void The_script_file_has_25_part_a_lines()
    {
        var script = ScriptScore.Load(Path.Combine(Root(), "demo", "feedback-script-v2.tsv"));
        Assert.Equal(Enumerable.Range(1, 25).Select(k => $"A{k}"), script.Select(l => l.Id));
        Assert.Equal("The flat costs ₹1,20,00,000.", script[5].Expected);
    }
}
