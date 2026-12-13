using System.Windows;
using VoicePc.Feedback;

namespace VoicePc.Bar;

/// <summary>
/// What <see cref="BarController"/> needs from the window that draws <see cref="BarState"/>: today's strip
/// (<see cref="BarWindow"/>) or the island (<see cref="IslandWindow"/>). Both never take focus.
/// </summary>
internal interface IBarView
{
    /// <summary>The Windows theme or high contrast changed.</summary>
    event Action? ThemeChanged;

    /// <summary>Docked to the top edge (the strip only; the island always floats).</summary>
    bool Docked { get; }

    /// <summary>Where the help and history panels open under, in screen DIPs.</summary>
    Rect PanelAnchor { get; }

    /// <summary>Open the panels centred under <see cref="PanelAnchor"/> rather than under its right-hand end.</summary>
    bool CentrePanels { get; }

    void Show();

    void Close();

    void Render(BarState s);

    void SetHistoryOpen(bool open);

    void Announce(string text, bool important);

    void ApplyTheme(Theme newTheme);

    void SetDocked(bool toTop);
}
