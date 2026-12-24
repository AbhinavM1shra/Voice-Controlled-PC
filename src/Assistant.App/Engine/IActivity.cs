namespace Assistant.App.Engine;

/// <summary>One thing that was said, and what came of it.</summary>
/// <param name="Did">"Opened Word", "Did nothing".</param>
/// <param name="Help">What was heard, and when.</param>
/// <param name="IsDictation">It was typed, and not done.</param>
/// <param name="Text">What was dictated; otherwise empty.</param>
/// <param name="Buttons">Only in pretend data: what the design draws.</param>
/// <param name="Note">The words in place of the buttons. Only in pretend data, too.</param>
internal sealed record ActivityLine(string Id, DateTime At, string Did, string Help, bool IsDictation, string Text = "", IReadOnlyList<string>? Buttons = null, string? Note = null);

/// <summary>
/// What was said and done, for the page Activity. <see cref="RealActivity"/> is the engine's list; the pretend one is for
/// --pretend, the pictures and the tests. Nothing here waits for the engine or for a file.
/// </summary>
internal interface IActivity
{
    /// <summary>The newest first.</summary>
    IReadOnlyList<ActivityLine> Now { get; }

    /// <summary>How much its file takes; 0: there is none. It asks the disk.</summary>
    long Bytes { get; }

    /// <summary>What went wrong with its file; null: nothing.</summary>
    string? Problem { get; }

    /// <summary><see cref="Now"/> or <see cref="Problem"/> is another one. Raised on any thread, which must not be made to wait.</summary>
    event Action? Changed;

    /// <summary>Keeps the list in the user's folder for so many days; or deletes that file and keeps it only in memory.</summary>
    void Keep(bool on, int days);

    /// <summary>Empties the list, its file, and what "type that again" remembers.</summary>
    void DeleteAll();

    /// <summary>Writes all of it into a file that Excel opens.</summary>
    /// <returns>Why not, for the user to read; null: it is done.</returns>
    Task<string?> SaveAsync(string path);

    bool IsPretend { get; }
}
