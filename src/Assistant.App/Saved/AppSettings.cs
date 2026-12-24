using Assistant.App.Engine;
using Assistant.Theme;

namespace Assistant.App.Saved;

/// <summary>Everything the app remembers. Each has the value here until the user changes it.</summary>
internal sealed record AppSettings
{
    public Appearance Appearance { get; init; } = Appearance.Windows;

    /// <summary>The status bar is above the taskbar, and not at the top of the screen.</summary>
    public bool BarAtBottom { get; init; }

    /// <summary>The panel with what was dictated. Off at first: for it, documents are read that the user dictates into.</summary>
    public bool ShowsWords { get; init; }

    /// <summary>Words that it was unsure about are marked. Off at first, for the same reason.</summary>
    public bool MarksUnsure { get; init; }

    /// <summary>What the engine runs with.</summary>
    public VoiceSettings Voice { get; init; } = new();

    /// <summary>Where the main window was; null: in the middle of the screen, in the design's size.</summary>
    public WindowPlace? Window { get; init; }

    /// <summary>Keep the list of what was said and done in a file. Off: it is gone when the app quits.</summary>
    public bool KeepsActivity { get; init; }

    /// <summary>For how many days, when it is kept.</summary>
    public int ActivityDays { get; init; } = 30;

    /// <summary>What <see cref="ActivityDays"/> can be.</summary>
    public static IReadOnlyList<int> ActivityChoices { get; } = [7, 30, 90];

    /// <summary>What to do with new versions of the app.</summary>
    public UpdateWishes Updates { get; init; } = new();

    /// <summary>Ask before a large download, and before any while the internet has a limit.</summary>
    public bool AsksBigDownloads { get; init; } = true;

    /// <summary>The user has been told that closing the window leaves the app on.</summary>
    public bool KnowsTheIcon { get; init; }
}
