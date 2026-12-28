using Assistant.Contracts;

namespace Assistant.Understand;

/// <summary>
/// 23 Dec 2026: the screen lists every control that shares a name (each "Delete" of a list has its own number).
/// Where only the names matter, the first of each (nearest the focus) stands for the rest, so prompts stay short.
/// </summary>
public static class SameNamedControls
{
    public static IEnumerable<ControlInfo> FirstOfEachName(this IEnumerable<ControlInfo> controls) =>
        controls.DistinctBy(c => (c.Name.Trim().ToLowerInvariant(), c.ControlType, c.Landmark));
}

/// <summary>Builds intent.target for things that are not fuzzy-matched by name.</summary>
internal static class Targets
{
    public static IntentTarget Of(ControlInfo control, ScreenSnapshot screen) =>
        new(control.Id, control.Name, control.ControlType, screen.FocusedApp.Name);

    /// <summary>The focused field, as the control in the snapshot with the same name and type.</summary>
    public static IntentTarget? FocusedField(ScreenSnapshot screen)
    {
        if (screen.FocusedField is not { } field) return null;
        var control = screen.Controls.FirstOrDefault(c => c.Name == field.Name && c.ControlType == field.ControlType)
            ?? screen.Controls.FirstOrDefault(c => c.Name == field.Name);
        return new IntentTarget(control?.Id, field.Name, field.ControlType, screen.FocusedApp.Name);
    }

    /// <summary>The focused window: a control with the window pattern, ideally titled like the app.</summary>
    public static IntentTarget FocusedWindow(ScreenSnapshot screen)
    {
        var title = screen.FocusedApp.WindowTitle;
        var windows = screen.Controls.Where(c => c.Patterns.Contains(ControlPattern.Window) || c.ControlType == "Window").ToList();
        var window = windows.FirstOrDefault(c => c.Name == title) ?? windows.FirstOrDefault();
        return window is null
            ? new IntentTarget(null, title, "Window", screen.FocusedApp.Name)
            : Of(window, screen);
    }
}

/// <summary>intent.t_start_ms / t_end_ms on the shared clock.</summary>
internal static class Timing
{
    /// <summary>
    /// Utterance end = speech t_ms - latency_ms; start = end - audio_ms. If the given words all
    /// have timings, the span runs from the first word's start to the last word's end;
    /// otherwise it is the whole utterance (example B, where timings are null).
    /// </summary>
    public static (long Start, long End) Span(SpeechResult speech, IEnumerable<int> wordIndices)
    {
        var end = Math.Max(0, speech.TMs - speech.LatencyMs);
        var start = Math.Max(0, end - speech.AudioMs);
        var indices = wordIndices.ToList();
        if (indices.Count > 0 && speech.Words.Count > 0)
        {
            var first = indices.Min();
            var last = indices.Max();
            if (last < speech.Words.Count && speech.Words[first].StartMs is int from && speech.Words[last].EndMs is int to)
            {
                return (start + from, start + to);
            }
        }
        return (start, end);
    }
}
