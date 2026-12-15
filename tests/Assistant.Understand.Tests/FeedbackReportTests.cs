using Assistant.Contracts;
using Assistant.Understand.Feedback;

namespace Assistant.Understand.Tests;

/// <summary>
/// Feedback experiment 1, step 6 (15 Dec 2026): the console's report. The same session as
/// tools/feedback-report/test_feedback_report.py, so the console and the tool agree.
/// </summary>
public class FeedbackReportTests
{
    private static FeedbackTypedWord Word(string text, double conf, Doubt doubt, bool last = false) => new(text, [0], conf, doubt, last);

    private static FeedbackUtterance Utterance(int id, params FeedbackTypedWord[] typed) => new()
    {
        TMs = 1000, Session = "s", UtteranceId = id, IntentId = id, App = new FeedbackApp("notepad", "Notepad"), EndReason = EndReason.Silence,
        Confidence = 0.2, Heard = [], TypedText = string.Join(" ", typed.Select(t => t.Text)), Typed = typed, Dropped = [],
        BoostedText = null, UnboostedText = null, UnboostedMs = null, Status = ActionStatus.Done,
    };

    private static FeedbackAction Action(int id, int index, FeedbackActionKind kind, FeedbackHow how = FeedbackHow.Panel) => new()
    {
        TMs = 2000, Session = "s", UtteranceId = id, IntentId = id, WordIndex = index, Action = kind, Before = "x", After = null,
        Doubt = Doubt.None, Conf = null, MsSinceTyped = 1000, How = how,
    };

    private static readonly FeedbackUtterance[] Utterances =
    [
        Utterance(1, Word("Call", 0.95, Doubt.None), Word("Rahl", 0.21, Doubt.Red), Word("on", 0.9, Doubt.None), Word("Friday.", 0.48, Doubt.Yellow, last: true)),
        Utterance(2, Word("open", 0.95, Doubt.None), Word("word", 0.92, Doubt.Yellow), Word("now", 0.7, Doubt.None, last: true)),
    ];

    private static readonly FeedbackAction[] Actions =
    [
        Action(1, 1, FeedbackActionKind.Replaced, FeedbackHow.Edit),
        Action(1, 3, FeedbackActionKind.MarkedWrong),
        Action(1, 3, FeedbackActionKind.MarkedRight),
        Action(2, 2, FeedbackActionKind.Deleted),
        Action(2, 0, FeedbackActionKind.Selected),
    ];

    [Fact]
    public void The_report_counts_words_colours_and_corrections()
    {
        var report = FeedbackReport.Build(Utterances, Actions);

        Assert.Equal((2, 7, 1, 2), (report.Dictations, report.Words, report.Red, report.Yellow));
        Assert.Equal((2, 1, 0), (report.Corrected, report.CaughtRed, report.CaughtYellow)); // "Rahl" caught; "now" missed
        Assert.Equal((1, 2), (report.CorrectedLast, report.WordsLast));
        Assert.Equal(1, report.MarkedRight); // "Friday." marked wrong, then right
        Assert.Equal(1, report.Actions["replaced (edit)"]);
        Assert.Equal(1, report.Actions["deleted (panel)"]);
    }

    [Fact]
    public void The_lines_say_the_catch_rate_and_the_last_word_share()
    {
        var lines = FeedbackReport.Build(Utterances, Actions).Lines().ToList();

        Assert.Contains("    caught: 1 of 2 corrected word(s) were coloured (50%): red 1, yellow 0, missed 1", lines);
        Assert.Contains("    last word heard: 1 of 2 corrected (50%), 2 of 7 typed (29%)", lines);
        Assert.Contains("    2 dictation(s), 7 typed word(s): 1 red (14%), 2 yellow (29%)", lines);
    }

    [Fact]
    public void Words_cleared_with_others_are_not_corrections()
    {
        // 15 Dec 2026 live run: a select-all delete was 21 "corrections". A word marked wrong
        // before the wipe stays corrected.
        var report = FeedbackReport.Build(Utterances,
        [
            Action(1, 0, FeedbackActionKind.Cleared, FeedbackHow.Edit),
            Action(1, 1, FeedbackActionKind.Cleared, FeedbackHow.Edit),
            Action(2, 1, FeedbackActionKind.MarkedWrong),
            Action(2, 1, FeedbackActionKind.Cleared, FeedbackHow.Edit),
        ]);

        Assert.Equal((1, 0, 1), (report.Corrected, report.CaughtRed, report.CaughtYellow)); // only "word"
        Assert.Equal(2, report.Cleared);
        Assert.Contains("    cleared: 2 word(s) went with others in one edit (a select-all delete, a sent message): not counted as corrected",
            report.Lines().ToList());
    }

    [Fact]
    public void An_empty_session_says_so()
    {
        var lines = FeedbackReport.Build([], []).Lines().ToList();

        Assert.Contains("    0 dictation(s), 0 typed word(s): 0 red (-), 0 yellow (-)", lines);
        Assert.Contains("    the tester did nothing to any word", lines);
        Assert.Contains("    no word was corrected (deleted, replaced or marked wrong)", lines);
    }

    [Fact]
    public void Actions_on_words_never_logged_are_counted_but_correct_nothing()
    {
        var report = FeedbackReport.Build(Utterances, [Action(9, 0, FeedbackActionKind.Deleted)]);

        Assert.Equal(0, report.Corrected);
        Assert.Equal(1, report.Actions["deleted (panel)"]);
    }
}
