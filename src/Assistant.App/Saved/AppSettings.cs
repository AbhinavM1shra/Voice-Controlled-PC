using Assistant.App.Engine;
using Assistant.Theme;

namespace Assistant.App.Saved;

/// <summary>Everything the app remembers. Each has the value here until the user changes it.</summary>
internal sealed record AppSettings
{
    public Appearance Appearance { get; init; } = Appearance.Windows;

    /// <summary>What the engine runs with.</summary>
    public VoiceSettings Voice { get; init; } = new();

    /// <summary>Where the main window was; null: in the middle of the screen, in the design's size.</summary>
    public WindowPlace? Window { get; init; }

    /// <summary>The user has been told that closing the window leaves the app on.</summary>
    public bool KnowsTheIcon { get; init; }
}
