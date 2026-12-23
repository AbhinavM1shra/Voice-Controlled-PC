namespace Assistant.Understand.Dictation.Formatting;

/// <param name="Text">What was left out.</param>
/// <param name="Why">For the user to read.</param>
public sealed record LeftOut(string Text, string Why);

/// <summary>
/// What may become one of the user's words (24 Dec 2026). A word and what it sounds like change dictated text wherever they are
/// heard, however sure the recogniser was, so everyday words must not be among them.
/// </summary>
public static class WordRules
{
    /// <summary>A sound needs this many letters: "ro" is in too much of what people say.</summary>
    public const int MinSoundLetters = 3;

    /// <summary>The word as it will be kept, or why it can't be one.</summary>
    public static (string? Word, string? Why) Word(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, "Type the word first.");
        if (!text.Any(char.IsLetterOrDigit)) return (null, $"There is no letter in “{Short(text)}”.");
        if (HexWords.Clean(text, int.MaxValue) is not { } word) return (null, $"“{Short(text)}” is too long. Use up to {UserVocabulary.MaxTermChars} letters.");
        return CorrectionPairs.IsEveryday(word) ? (null, $"“{word}” is an everyday word, so this would change it everywhere.") : (word, null);
    }

    /// <summary>One of the things a word sounds like, as it will be kept, or why it can't be one.</summary>
    public static (string? Sound, string? Why) Sound(string text)
    {
        if (text.Count(char.IsLetterOrDigit) < MinSoundLetters) return (null, $"“{Short(text)}” is too short. Use at least {MinSoundLetters} letters.");
        if (HexWords.Clean(text, UserVocabulary.MaxSpellingWords) is not { } sound)
            return (null, $"“{Short(text)}” is too long. Use up to {UserVocabulary.MaxSpellingWords} words and {UserVocabulary.MaxTermChars} letters.");
        return !CorrectionPairs.IsEveryday(sound) ? (sound, null)
            : (null, sound.Contains(' ') ? $"“{sound}” is only everyday words, so this would change them everywhere." : $"“{sound}” is an everyday word, so this would change it everywhere.");
    }

    /// <summary>A word with what it sounds like, all of it allowed; or the first reason why not.</summary>
    public static (UserTerm? Term, string? Why) Check(string text, IReadOnlyList<string> sounds)
    {
        var (word, why) = Word(text);
        if (word is null) return (null, why);
        if (sounds.Count > UserVocabulary.MaxSpellings) return (null, $"That is {sounds.Count} ways it can sound. Use up to {UserVocabulary.MaxSpellings}.");
        var good = new List<string>();
        foreach (var said in sounds)
        {
            var (sound, whyNot) = Sound(said);
            if (sound is null) return (null, whyNot);
            good.Add(sound);
        }
        return (new UserTerm(word, good), null);
    }

    /// <summary>A whole list: what of it is new to these words, and what is left out.</summary>
    public static (IReadOnlyList<UserTerm> New, IReadOnlyList<LeftOut> Out) Check(IEnumerable<UserTerm> list, IReadOnlyList<UserTerm> have)
    {
        var words = new List<UserTerm>();
        var left = new List<LeftOut>();
        foreach (var term in list)
        {
            var (word, why) = Word(term.Term);
            if (word is null)
            {
                left.Add(new LeftOut(term.Term, why!));
                continue;
            }
            var old = have.FirstOrDefault(t => UserVocabulary.Same(t.Term, word));
            var sounds = new List<string>();
            foreach (var said in term.SoundsLike)
            {
                var (sound, whyNot) = Sound(said);
                if (sound is null) left.Add(new LeftOut($"{word} = {said}", whyNot!));
                else if (!UserVocabulary.Same(sound, word) && old?.SoundsLike.Any(s => UserVocabulary.Same(s, sound)) != true && !sounds.Contains(sound, StringComparer.OrdinalIgnoreCase)) sounds.Add(sound);
            }
            var at = words.FindIndex(t => UserVocabulary.Same(t.Term, word));
            if (at >= 0) words[at] = words[at] with { SoundsLike = [.. words[at].SoundsLike.Concat(sounds).Distinct(StringComparer.OrdinalIgnoreCase).Take(UserVocabulary.MaxSpellings)] };
            else if (old is not null && sounds.Count == 0) left.Add(new LeftOut(word, "It is in your list already."));
            else if (old is null && have.Count + words.Count(w => !have.Any(h => UserVocabulary.Same(h.Term, w.Term))) >= UserVocabulary.MaxTerms) left.Add(new LeftOut(word, $"Your list is full: {UserVocabulary.MaxTerms} words."));
            else words.Add(new UserTerm(word, [.. sounds.Take(UserVocabulary.MaxSpellings)]));
        }
        return (words, left);
    }

    private static string Short(string text) => text.Trim() is { Length: > 30 } long_ ? long_[..30].TrimEnd() + "…" : text.Trim();
}
