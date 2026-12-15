using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Understand.Feedback;

/// <summary>
/// Feedback experiment 1, step 6 (15 Dec 2026): the session's numbers, from its feedback.utterance
/// and feedback.action records (the same ones tools/feedback-report reads back). A word counts as
/// corrected when the tester deleted it, replaced it, or marked it wrong and did not later mark it
/// right; a word cleared with others in one edit (a select-all delete, a sent message) is not.
/// Caught: a corrected word was red or yellow. Pure.
/// </summary>
public sealed record FeedbackReport(
    int Dictations,
    int Words,
    int Red,
    int Yellow,
    int Corrected,
    int CaughtRed,
    int CaughtYellow,
    int CorrectedLast,
    int WordsLast,
    int MarkedRight,
    IReadOnlyDictionary<string, int> Actions,
    int Cleared = 0)
{
    public static FeedbackReport Build(IEnumerable<FeedbackUtterance> utterances, IEnumerable<FeedbackAction> actions)
    {
        var words = new Dictionary<(int Utterance, int Intent, int Index), FeedbackTypedWord>();
        var dictations = 0;
        foreach (var u in utterances)
        {
            dictations++;
            if (u.Typed is null) continue;
            for (var i = 0; i < u.Typed.Count; i++) words[(u.UtteranceId, u.IntentId, i)] = u.Typed[i];
        }

        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var changed = new HashSet<(int, int, int)>(); // deleted or replaced
        var mark = new Dictionary<(int, int, int), bool>(); // last mark: true wrong, false right
        var cleared = new HashSet<(int, int, int)>(); // gone in a wipe: not a correction
        foreach (var a in actions)
        {
            var name = ContractEnum.ToWire(a.Action);
            var key = $"{name} ({ContractEnum.ToWire(a.How)})";
            counts[key] = counts.GetValueOrDefault(key) + 1;
            var word = (a.UtteranceId, a.IntentId, a.WordIndex);
            switch (a.Action)
            {
                case FeedbackActionKind.Deleted or FeedbackActionKind.Replaced:
                    changed.Add(word);
                    break;
                case FeedbackActionKind.Cleared:
                    cleared.Add(word);
                    break;
                case FeedbackActionKind.MarkedWrong:
                    mark[word] = true;
                    break;
                case FeedbackActionKind.MarkedRight:
                    mark[word] = false;
                    break;
            }
        }
        var corrected = changed.Concat(mark.Where(m => m.Value).Select(m => m.Key)).Where(words.ContainsKey).ToHashSet();
        var markedRight = mark.Count(m => !m.Value && !changed.Contains(m.Key) && words.ContainsKey(m.Key));

        return new FeedbackReport(
            dictations,
            words.Count,
            words.Values.Count(w => w.Doubt == Doubt.Red),
            words.Values.Count(w => w.Doubt == Doubt.Yellow),
            corrected.Count,
            corrected.Count(k => words[k].Doubt == Doubt.Red),
            corrected.Count(k => words[k].Doubt == Doubt.Yellow),
            corrected.Count(k => words[k].IsLastWord),
            words.Values.Count(w => w.IsLastWord),
            markedRight,
            counts,
            cleared.Count(k => words.ContainsKey(k) && !corrected.Contains(k)));
    }

    /// <summary>The report as console lines.</summary>
    public IEnumerable<string> Lines()
    {
        yield return "  Feedback report:";
        yield return $"    {Dictations} dictation(s), {Words} typed word(s): {Red} red ({Share(Red, Words)}), {Yellow} yellow ({Share(Yellow, Words)})";
        yield return Actions.Count == 0
            ? "    the tester did nothing to any word"
            : $"    actions: {string.Join(", ", Actions.Select(a => $"{a.Key} {a.Value}"))}";
        var caught = CaughtRed + CaughtYellow;
        yield return Corrected == 0
            ? "    no word was corrected (deleted, replaced or marked wrong)"
            : $"    caught: {caught} of {Corrected} corrected word(s) were coloured ({Share(caught, Corrected)}): red {CaughtRed}, yellow {CaughtYellow}, missed {Corrected - caught}";
        if (Cleared > 0)
            yield return $"    cleared: {Cleared} word(s) went with others in one edit (a select-all delete, a sent message): not counted as corrected";
        yield return $"    red words corrected: {CaughtRed} of {Red} ({Share(CaughtRed, Red)}); yellow: {CaughtYellow} of {Yellow} ({Share(CaughtYellow, Yellow)}); marked right: {MarkedRight}";
        yield return $"    last word heard: {CorrectedLast} of {Corrected} corrected ({Share(CorrectedLast, Corrected)}), {WordsLast} of {Words} typed ({Share(WordsLast, Words)})";
    }

    private static string Share(int part, int whole) =>
        whole == 0 ? "-" : (100.0 * part / whole).ToString("0", CultureInfo.InvariantCulture) + "%";
}
