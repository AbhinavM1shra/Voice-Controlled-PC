using System.Windows;

namespace Assistant.App;

/// <summary>How windows are opened. The tests put something else here, so that no windows appear on the screen.</summary>
internal static class Windows
{
    /// <summary>On top of another window, which waits until this one is closed.</summary>
    public static Action<Window> ShowOnTop { get; set; } = window => window.ShowDialog();

    /// <summary>A page of Windows Settings, by its name there: "privacy-microphone".</summary>
    public static Action<string> OpenSettings { get; set; } = page =>
    {
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"ms-settings:{page}") { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Some companies take Windows Settings away. Then there is nothing to open.
        }
    };

    /// <summary>A window of its own.</summary>
    public static Action<Window> Show { get; set; } = window => window.Show();
}
