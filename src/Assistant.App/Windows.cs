using System.Windows;

namespace Assistant.App;

/// <summary>How windows are opened. The tests put something else here, so that no windows appear on the screen.</summary>
internal static class Windows
{
    /// <summary>On top of another window, which waits until this one is closed.</summary>
    public static Action<Window> ShowOnTop { get; set; } = window => window.ShowDialog();

    /// <summary>A window of its own.</summary>
    public static Action<Window> Show { get; set; } = window => window.Show();
}
