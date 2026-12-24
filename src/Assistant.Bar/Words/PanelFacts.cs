using System.Windows;

namespace Assistant.Bar;

/// <param name="Index">Which word of the dictation it is.</param>
/// <param name="Text">With its punctuation.</param>
public sealed record PanelWord(int Index, string Text, Unsure Unsure = Unsure.No);

/// <summary>One dictation.</summary>
/// <param name="App">Where it was typed: "Notepad".</param>
/// <param name="CanChange">It is still known where its words are in that app.</param>
public sealed record PanelText(int Id, string App, IReadOnlyList<PanelWord> Words, bool CanChange = true);

/// <summary>What is on the panel with the dictated words. The words are in memory only.</summary>
/// <param name="Texts">The last one last.</param>
/// <param name="Marks">Unsure words are marked.</param>
/// <param name="Learns">Names that the user corrects are learnt, so it matters why they change a word.</param>
/// <param name="ShowsEmpty">It is there before anything was dictated: the user has just turned it on.</param>
public sealed record PanelFacts(IReadOnlyList<PanelText> Texts, bool Marks, bool Learns, bool ShowsEmpty = false);

/// <summary>What became of a change.</summary>
public enum PanelAnswer
{
    Done,

    /// <summary>Another text is there by now.</summary>
    Moved,

    /// <summary>Nobody knows any more where the word is.</summary>
    Gone,

    /// <summary>The app with the word is not in front.</summary>
    NotInFront,

    /// <summary>It is paused, or waits for a yes or no.</summary>
    NotNow,

    Failed,
}

/// <summary>What the panel's controls do. They are called away from the bar's thread; a dictation goes by its number and a word by its index.</summary>
public sealed record PanelButtons
{
    /// <summary>What the word could be instead.</summary>
    public Func<int, int, IReadOnlyList<string>> Suggestions { get; init; } = (_, _) => [];

    /// <summary>Where the word is on the screen, in real pixels; null: nobody knows.</summary>
    public Func<int, int, Task<Rect?>> Place { get; init; } = (_, _) => Task.FromResult<Rect?>(null);

    /// <summary>Changes the word, or (null) takes it out. True: it had been misheard.</summary>
    public Func<int, int, string?, bool, Task<PanelAnswer>> Change { get; init; } = (_, _, _, _) => Task.FromResult(PanelAnswer.Failed);

    /// <summary>The word is right.</summary>
    public Action<int, int> Right { get; init; } = (_, _) => { };

    /// <summary>The user has closed the panel.</summary>
    public Action Close { get; init; } = () => { };
}
