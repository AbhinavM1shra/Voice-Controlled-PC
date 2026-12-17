using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Understand.Feedback;

/// <summary>
/// Feedback experiment 1, step 6 (15 Dec 2026): the session's numbers, from its feedback.utterance
/// and feedback.action records (the same ones tools/feedback-report reads back). A word counts as
/// corrected when the tester deleted it, replaced it, or marked it wrong and did not later mark it
/// right; a word cleared with others in one edit (a select-all delete, a sent message) is not. Round 3: a word a
/// short dictation replaced (replaced_by_dictation) is corrected, one a long dictation overwrote is not, and neither
/// is one that only lost or gained punctuation.
/// Caught: a corrected word was red or yellow. Round 2, step 2: dictation normal mode would have held back or
/// dropped (would_drop) is counted on its own too, and <see cref="WithoutWouldDrop"/> is the report without it. Pure.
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
    int Cleared = 0,
    int WouldDropDictations = 0,
    int WouldDropWords = 0,
    int WouldDropNoise = 0,
    FeedbackReport? WithoutWouldDrop = null,
    int Overwritten = 0)
{
    public static FeedbackReport Build(IEnumerable<FeedbackUtterance> utterances, IEnumerable<FeedbackAction> actions)
    {
        var all = utterances.ToList();
        var actionList = actions.ToList();
        var report = Count(all, actionList);
        var wouldDrop = all.Where(u => u.WouldDrop).ToList();
        if (wouldDrop.Count == 0) return report;
        return report with
        {
            WouldDropDictations = wouldDrop.Count,
            WouldDropWords = wouldDrop.Sum(u => u.Typed?.Count ?? 0),
            WouldDropNoise = wouldDrop.Count(u => u.WouldDropReason == WouldDropReason.Noise),
            WithoutWouldDrop = Count(all.Where(u => !u.WouldDrop).ToList(), actionList),
        };
    }

    private static FeedbackReport Count(IReadOnlyList<FeedbackUtterance> utterances, IReadOnlyList<FeedbackAction> actions)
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
        var overwritten = new HashSet<(int, int, int)>(); // a long dictation typed over it: not a correction
        var deleted = new HashSet<(int, int, int)>();
        foreach (var a in actions)
        {
            var name = ContractEnum.ToWire(a.Action);
            var key = $"{name} ({ContractEnum.ToWire(a.How)})";
            counts[key] = counts.GetValueOrDefault(key) + 1;
            var word = (a.UtteranceId, a.IntentId, a.WordIndex);
            switch (a.Action)
            {
                case FeedbackActionKind.Deleted:
                    if (changed.Add(word)) deleted.Add(word);
                    break;
                case FeedbackActionKind.Replaced when SaidWord.OnlyPunctuation(a.Before, a.After):
                    break; // "Rahul." made "Rahul": no word was wrong
                case FeedbackActionKind.Replaced or FeedbackActionKind.ReplacedByDictation:
                    changed.Add(word);
                    break;
                case FeedbackActionKind.Cleared:
                    // Cleared after deleted: the rest of a one-line field went in the same go, so the deletion was no correction.
                    if (deleted.Remove(word)) changed.Remove(word);
                    cleared.Add(word);
                    break;
                case FeedbackActionKind.Overwritten:
                    overwritten.Add(word);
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
            cleared.Count(k => words.ContainsKey(k) && !corrected.Contains(k)),
            Overwritten: overwritten.Count(k => words.ContainsKey(k) && !corrected.Contains(k)));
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
            yield return $"    cleared: {Cleared} word(s) went with others in one edit (a select-all delete, a sent message, an address bar used): not counted as corrected";
        if (Overwritten > 0)
            yield return $"    overwritten: {Overwritten} word(s) were still selected from the panel when a longer dictation was typed: not counted as corrected";
        yield return $"    red words corrected: {CaughtRed} of {Red} ({Share(CaughtRed, Red)}); yellow: {CaughtYellow} of {Yellow} ({Share(CaughtYellow, Yellow)}); marked right: {MarkedRight}";
        yield return $"    last word heard: {CorrectedLast} of {Corrected} corrected ({Share(CorrectedLast, Corrected)}), {WordsLast} of {Words} typed ({Share(WordsLast, Words)})";
        if (WithoutWouldDrop is { } kept)
        {
            yield return $"    would drop: {WouldDropDictations} dictation(s), {WouldDropWords} word(s) normal mode would hold back or drop " +
                $"(noise {WouldDropNoise}, unsure {WouldDropDictations - WouldDropNoise}); counted above, shown grey";
            var keptCaught = kept.CaughtRed + kept.CaughtYellow;
            yield return $"    without them: {kept.Words} typed word(s): {kept.Red} red, {kept.Yellow} yellow; " +
                $"corrected {kept.Corrected}, caught {keptCaught} of {kept.Corrected} ({Share(keptCaught, kept.Corrected)})";
        }
    }

    private static string Share(int part, int whole) =>
        whole == 0 ? "-" : (100.0 * part / whole).ToString("0", CultureInfo.InvariantCulture) + "%";
}
