namespace Assistant.App.Engine;

/// <summary>What the user has added and taught, as it is at one moment.</summary>
/// <param name="Words">The last one added first.</param>
/// <param name="Corrections">What the user has corrected once, and is not learned yet. The last one first.</param>
/// <param name="Fixes">What it changes by itself, because it learned that from the user's corrections.</param>
/// <param name="Learning">What it would learn when it is corrected once more. In the real app the same as <paramref name="Corrections"/>.</param>
/// <param name="Phrases">Other ways to say a command. The last one first.</param>
/// <param name="Apps">Short names for apps, in the order they were added.</param>
/// <param name="Problem">Why a file of theirs could not be read; null: nothing is wrong.</param>
internal sealed record YourLists(IReadOnlyList<Word> Words, IReadOnlyList<Correction> Corrections, IReadOnlyList<Correction> Fixes, IReadOnlyList<Correction> Learning, IReadOnlyList<Phrase> Phrases, IReadOnlyList<AppName> Apps, string? Problem = null)
{
    public static YourLists Empty { get; } = new([], [], [], [], [], []);
}

/// <summary>A name or word it should know.</summary>
/// <param name="Sounds">What it is heard as when that is something else, with commas; often empty.</param>
/// <param name="IsLearned">It comes from the user's corrections.</param>
/// <param name="Kind">What it is, such as a name. Only pretend data has it: nothing uses it yet.</param>
/// <param name="Note">What else there is to say about it. Only in pretend data, too.</param>
internal sealed record Word(string Text, string Sounds = "", bool IsLearned = false, string Kind = "", string Note = "");

/// <summary>What the user has corrected.</summary>
/// <param name="Wrong">What had been typed.</param>
/// <param name="Right">What they made of it.</param>
/// <param name="Help">What there is to say about it.</param>
/// <param name="Kind">What the word is. Only pretend data has it.</param>
internal sealed record Correction(string Wrong, string Right, string Help, string Kind = "");

/// <summary>Another way to say a command, that the user said yes to.</summary>
/// <param name="Does">What it does, in plain words.</param>
internal sealed record Phrase(string Say, string Does);

/// <summary>An app and the user's short name for it.</summary>
/// <param name="Color">The colour of its tile. Only pretend data has it, and there it is the app's own; empty: one of the theme's.</param>
/// <param name="IsInstalled">False: it is no longer on this PC.</param>
internal sealed record AppName(string Name, string Say, string Color = "", bool IsInstalled = true)
{
    public string Letter => Name[..1].ToUpperInvariant();

    public string Help => $"Say “{Say}”";
}

/// <summary>What is in a file with a list of words.</summary>
/// <param name="New">What can be added.</param>
/// <param name="LeftOut">What can't, and why.</param>
/// <param name="Problem">Why the file can't be used at all; null: it can.</param>
internal sealed record WordList(IReadOnlyList<Word> New, IReadOnlyList<LeftOut> LeftOut, string? Problem = null);

/// <summary>Something in a file that is not added.</summary>
internal sealed record LeftOut(string Text, string Why);

/// <summary>
/// The user's own lists, for the windows. <see cref="RealYourWords"/> are the files that the engine uses, too; the pretend one
/// (<see cref="Pretend.PretendYourWords"/>) is for --pretend, the pictures and the tests. Nothing here waits for a file.
/// </summary>
internal interface IYourWords
{
    /// <summary>Empty until the files have been read, which takes a moment at the start.</summary>
    YourLists Now { get; }

    /// <summary><see cref="Now"/> is another one, because of the user, or because something was learned by voice. Raised on any thread.</summary>
    event Action? Changed;

    /// <summary>Adds a word, or what it sounds like to a word that is there.</summary>
    /// <returns>Why not, for the user to read; null: it is done.</returns>
    Task<string?> AddAsync(Word word);

    /// <summary>Writes a word in another way, or changes what it sounds like, in one step.</summary>
    /// <param name="text">The word as it is now.</param>
    /// <returns>Why not, for the user to read; null: it is done.</returns>
    Task<string?> ChangeAsync(string text, Word word);

    void Remove(Word word);

    /// <summary>Makes a word of a correction now, with what had been typed as its sound.</summary>
    void Learn(Correction correction);

    /// <summary>Forgets a correction, as if it had not been made.</summary>
    void Forget(Correction correction);

    /// <summary>It no longer changes this by itself. A word that was only learned for it goes, too.</summary>
    void Undo(Correction fix);

    void Remove(Phrase phrase);

    /// <summary>The names of all apps on this PC, in the order of the alphabet. It takes a moment.</summary>
    Task<IReadOnlyList<string>> InstalledAppsAsync();

    /// <summary>Gives an app a short name.</summary>
    /// <param name="old">The one this is a change of; null: a new one.</param>
    /// <returns>Why not, for the user to read; null: it is done.</returns>
    Task<string?> SetAsync(AppName? old, AppName now);

    void Remove(AppName app);

    /// <summary>Looks into a file with a list of words. Nothing is added.</summary>
    Task<WordList> ReadAsync(string path);

    void Add(IReadOnlyList<Word> words);

    /// <summary>Writes all words into a file.</summary>
    /// <returns>Why not, for the user to read; null: it is done.</returns>
    Task<string?> SaveCopyAsync(string path);

    /// <summary>These are made up, and their buttons that need a file say that they don't work.</summary>
    bool IsPretend { get; }
}
