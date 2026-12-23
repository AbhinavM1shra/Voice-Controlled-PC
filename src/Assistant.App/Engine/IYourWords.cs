namespace Assistant.App.Engine;

/// <summary>What the user has added and taught, as it is at one moment.</summary>
/// <param name="Words">The last one added first.</param>
/// <param name="Problem">Why their file could not be read; null: nothing is wrong.</param>
internal sealed record YourLists(IReadOnlyList<Word> Words, string? Problem = null)
{
    public static YourLists Empty { get; } = new([]);
}

/// <summary>A name or word it should know.</summary>
/// <param name="Sounds">What it is heard as when that is something else, with commas; often empty.</param>
/// <param name="IsLearned">It comes from the user's corrections.</param>
/// <param name="Kind">What it is, such as a name. Only pretend data has it: nothing uses it yet.</param>
/// <param name="Note">What else there is to say about it. Only in pretend data, too.</param>
internal sealed record Word(string Text, string Sounds = "", bool IsLearned = false, string Kind = "", string Note = "");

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
}
