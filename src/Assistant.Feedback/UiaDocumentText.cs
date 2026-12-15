using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.UIA3;

namespace Assistant.Feedback;

/// <summary>
/// <see cref="IDocumentText"/> through UI Automation's text pattern (Word, Notepad, browsers' text
/// areas), on its own MTA thread with its own automation object: Block 10's UIA thread is not
/// shared. Every call waits at most <see cref="CallWait"/>; an app that does not answer reads as
/// nothing this time.
/// </summary>
public sealed partial class UiaDocumentText : IDocumentText, IDisposable
{
    /// <summary>Longer documents are not followed (each reading is the whole text, every 300 ms).</summary>
    public const int MaxChars = 200_000;

    private static readonly TimeSpan CallWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UiaTimeout = TimeSpan.FromSeconds(1);

    private readonly BlockingCollection<Action<UIA3Automation>> _work = new();

    public UiaDocumentText()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "Assistant.Feedback UI Automation" };
        thread.SetApartmentState(ApartmentState.MTA); // UIA clients are meant to run in the MTA
        thread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    public DocumentRead? ReadFocused() => Run(automation =>
    {
        var focused = automation.FocusedElement();
        if (focused is null) return null;
        var key = string.Join(".", focused.Properties.RuntimeId.ValueOrDefault ?? []);
        var process = ProcessName(focused.Properties.ProcessId.ValueOrDefault);
        var window = GetForegroundWindow();
        if (focused.Properties.IsPassword.ValueOrDefault) return new DocumentRead(focused, key, window, process, null, "a password field");
        var pattern = focused.Patterns.Text.PatternOrDefault;
        if (pattern is null) return new DocumentRead(focused, key, window, process, null, $"{process} gives no text pattern for this field");
        var text = pattern.DocumentRange.GetText(MaxChars + 1);
        return text.Length > MaxChars
            ? new DocumentRead(focused, key, window, process, null, $"the document is longer than {MaxChars:N0} characters")
            : new DocumentRead(focused, key, window, process, text);
    });

    public string? Read(object element) => Run(_ =>
    {
        var pattern = ((AutomationElement)element).Patterns.Text.PatternOrDefault;
        var text = pattern?.DocumentRange.GetText(MaxChars + 1);
        return text is null || text.Length > MaxChars ? null : text;
    });

    public bool Select(object element, int start, string expected) => Run(_ =>
    {
        if (start < 0 || expected.Length == 0) return false;
        var pattern = ((AutomationElement)element).Patterns.Text.PatternOrDefault;
        if (pattern is null) return false;
        var range = pattern.DocumentRange.Clone();
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        if (start > 0)
        {
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, start);
            range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        }
        range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, expected.Length);
        // The text there is the word, and it is where it should be (character moves and text indices can differ).
        if (range.GetText(expected.Length + 1) != expected) return false;
        var prefix = pattern.DocumentRange.Clone();
        prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        if (prefix.GetText(start + 1).Length != start) return false;
        range.Select();
        var selection = pattern.GetSelection();
        return selection.Length > 0 && selection[0].GetText(expected.Length + 1) == expected;
    });

    public (int Start, string Text)? Selection(object element) => Run<(int, string)?>(_ =>
    {
        var pattern = ((AutomationElement)element).Patterns.Text.PatternOrDefault;
        var selection = pattern?.GetSelection();
        if (pattern is null || selection is not { Length: > 0 }) return null;
        var prefix = pattern.DocumentRange.Clone();
        prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection[0], TextPatternRangeEndpoint.Start);
        return (prefix.GetText(MaxChars + 1).Length, selection[0].GetText(MaxChars + 1));
    });

    public nint Foreground() => GetForegroundWindow();

    public void Dispose() => _work.CompleteAdding();

    /// <summary>Runs <paramref name="call"/> on the UIA thread; default when it fails, the element is gone or the app does not answer.</summary>
    private T? Run<T>(Func<UIA3Automation, T?> call)
    {
        var done = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _work.Add(automation =>
            {
                try
                {
                    done.SetResult(call(automation));
                }
                catch (Exception e) when (Expected(e))
                {
                    done.SetResult(default);
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            });
        }
        catch (InvalidOperationException)
        {
            return default; // disposed
        }
        return done.Task.Wait(CallWait) ? done.Task.Result : default;
    }

    private static bool Expected(Exception e) => e is COMException or ElementNotAvailableException or TimeoutException
        or InvalidOperationException or System.NotSupportedException or ArgumentException or InvalidCastException or FlaUIException;

    private void Loop(TaskCompletionSource ready)
    {
        UIA3Automation automation;
        try
        {
            automation = new UIA3Automation { ConnectionTimeout = UiaTimeout, TransactionTimeout = UiaTimeout };
        }
        catch (Exception e)
        {
            ready.SetException(e);
            return;
        }
        ready.SetResult();
        foreach (var item in _work.GetConsumingEnumerable()) item(automation); // each item catches its own exceptions
        automation.Dispose();
        _work.Dispose();
    }

    private static string ProcessName(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return "?";
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();
}
