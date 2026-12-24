using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;

namespace Assistant.Voice;

/// <summary>
/// What "It misheard me" on the panel teaches (stage 6 of the new UI): the same as when the user types the right word themselves, so only a name that sounds
/// like what was heard, and only when it is corrected the same way twice.
/// </summary>
internal static class WordLessons
{
    /// <param name="before">The dictation before the change, and <paramref name="after"/> it.</param>
    public static (IReadOnlyList<Correction> Noted, bool Learnt) Teach(CorrectionPairs pairs, UserVocabulary words, string before, string after)
    {
        var found = Corrections.Find(before, before, after).Where(CorrectionPairs.Safe).ToList();
        var learnt = false;
        foreach (var fix in pairs.Record(found)) learnt |= words.Add(fix.Term, [fix.Heard], learned: true);
        return (found, learnt);
    }

    public static void Unteach(CorrectionPairs pairs, UserVocabulary words, IReadOnlyList<Correction> noted)
    {
        // It was learnt by this very change, or not at all.
        foreach (var fix in noted.Where(pairs.TakeBack)) words.RemoveSpelling(fix.Term, fix.Heard);
    }
}
