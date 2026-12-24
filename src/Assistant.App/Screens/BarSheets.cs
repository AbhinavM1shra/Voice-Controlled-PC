using System.Windows;
using System.Windows.Controls;
using Assistant.Bar;

namespace Assistant.App.Screens;

/// <summary>The status bar for --screen, --screens and the tests: every state next to each other, as in design/ui-v8/controls/11-status-bar.</summary>
internal static class BarSheets
{
    /// <summary>The design's order, two in a row. The five about Windows' permission messages are a later stage: their places stay empty.</summary>
    private static readonly string?[] Places =
    [
        "Starting", "Ready", "Pointer over it", "Listening", "Hands-free", "Dictating", "Smiled", "Asleep", "Working", "Doing steps", "Waiting for yes", "Say yes", "Thumb too early", "Which one",
        "App question", "Numbers on", "Done", "Typed", "Word fixed", "Volume", "Pointing", "Gestures waiting", "Two people", "Camera off", "Not heard", "Not typed", "Cancelled", "Failed", "Window changed",
        "Blocked window", "Short commands only", "Muted in Windows", "No sound", "Checking", "Microphone changed", "Already open", "Paused", null, null, null, null, null, "Downloading", "Not installed",
        "Update ready", "Updating", "Notice", "No microphone",
    ];

    public static FrameworkElement States() => ControlSheets.Sheet(2416, 2152, sheet =>
    {
        for (var i = 0; i < Places.Length; i++)
            if (Places[i] is { } name) ControlSheets.Put(sheet, 32 + i % 2 * 584, 32 + i / 2 * 88, Bar(name));
    });

    public static BarView Bar(string name)
    {
        var view = new BarView();
        view.Show(BarExamples.Of(name, AppInfo.Name));
        view.ShowTools(name == "Pointer over it", canHelp: true);
        return view;
    }
}
