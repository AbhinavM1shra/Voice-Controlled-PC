using Assistant.Act.Platform;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Assistant.Act.Platform.Windows;

/// <summary>The text at the cursor of a box, through UI Automation's text pattern. On the UIA thread.</summary>
internal static class CaretText
{
    /// <summary>So long an app may take to show a selection: a browser does it in another process.</summary>
    private static readonly TimeSpan SelectWait = TimeSpan.FromMilliseconds(300);

    /// <summary>An app can count an emoji or a line end otherwise than we do; more differences than this are another text.</summary>
    private const int MostSteps = 200;

    /// <summary>
    /// Selects <paramref name="typed"/> where it stands right before the cursor. Looking, selecting and looking again what is selected are one call, so that
    /// nothing comes in between. When it is not there, or doesn't get selected, the cursor is where it was.
    /// </summary>
    public static BeforeCursor Select(AutomationElement box, string typed)
    {
        var want = OwnText.Normal(typed);
        if (want.Length == 0) return BeforeCursor.SomethingElse;
        if (box.Patterns.Text.PatternOrDefault is not { } text) return BeforeCursor.CantRead;
        if (text.GetSelection() is not [var caret]) return BeforeCursor.CantRead;
        if (caret.GetText(2).Length > 0) return BeforeCursor.SomethingElse; // Backspace would take that away
        var own = caret.Clone();
        own.MoveEndpointByRange(TextPatternRangeEndpoint.Start, own, TextPatternRangeEndpoint.End);
        own.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -want.Length);
        var last = 0;
        for (var steps = 0; ; steps++)
        {
            var stands = OwnText.Normal(own.GetText(2 * want.Length + 64));
            if (stands.Length == want.Length)
            {
                if (!OwnText.Same(stands, want)) return BeforeCursor.SomethingElse;
                break;
            }
            var step = stands.Length > want.Length ? 1 : -1;
            // Longer after it was shorter: the edge is in the middle of something.
            if (steps >= MostSteps || step == -last || own.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, step) == 0) return BeforeCursor.SomethingElse;
            last = step;
        }
        // Half of a line end must not stay behind, where an app counts it as two.
        if (own.GetText(1) == "\n")
        {
            var whole = own.Clone();
            if (whole.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1) != 0 && whole.GetText(2) == "\r\n") own = whole;
        }
        try
        {
            own.Select();
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); watch.Elapsed < SelectWait; Thread.Sleep(10))
                if (text.GetSelection() is [var selected] && OwnText.Same(selected.GetText(2 * want.Length + 64), want)) return BeforeCursor.Selected;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException or FlaUI.Core.Exceptions.FlaUIException)
        {
            // it can't select there
        }
        caret.Select();
        return BeforeCursor.CantRead;
    }

    /// <summary>What is around the cursor; null: the box doesn't say.</summary>
    public static CaretPlace? Read(AutomationElement box)
    {
        if (box.Patterns.Text.PatternOrDefault is not { } text || text.GetSelection() is not [var caret]) return null;
        var before = caret.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, before, TextPatternRangeEndpoint.Start);
        before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -CaretPlace.Reach);
        var after = caret.Clone();
        after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, after, TextPatternRangeEndpoint.End);
        after.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, CaretPlace.Reach);
        return new CaretPlace(before.GetText(2 * CaretPlace.Reach), caret.GetText(2 * CaretPlace.Reach), after.GetText(2 * CaretPlace.Reach));
    }
}
