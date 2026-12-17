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
            : new DocumentRead(focused, key, window, process, text)
            {
                Name = focused.Properties.Name.ValueOrDefault,
                Placeholder = focused.Properties.HelpText.ValueOrDefault,
                OneLine = OneLine(focused, window, text),
            };
    });

    private static bool OneLine(AutomationElement field, nint window, string text)
    {
        var type = field.Properties.ControlType.ValueOrDefault;
        if (type is not (ControlType.Edit or ControlType.ComboBox)) return false; // a Document is a page or a document
        var handle = field.Properties.NativeWindowHandle.ValueOrDefault;
        var dpi = GetDpiForWindow(window) is > 0 and var d ? d : 96;
        return IsOneLine(field.FrameworkAutomationElement.AriaProperties.ValueOrDefault,
            handle != 0 && (field.Properties.ClassName.ValueOrDefault ?? "").Contains("Edit", StringComparison.OrdinalIgnoreCase) ? GetWindowLongW(handle, GwlStyle) : null,
            field.Properties.BoundingRectangle.ValueOrDefault.Height * 96.0 / dpi, text);
    }

    /// <summary>
    /// Whether an edit control holds one line. Chrome, Edge and apps built on them say so (checked 17 Dec 2026: the
    /// address bar and input boxes give multiline=false, text areas and chat boxes multiline=true); a Win32 edit by its
    /// style; any other by having no line break and the height of one line.
    /// </summary>
    /// <param name="aria">UI Automation's AriaProperties ("expanded=false;multiline=false;...").</param>
    /// <param name="win32Style">The window style of a Win32 edit control; null for any other.</param>
    /// <param name="height">In pixels at 100% scale.</param>
    public static bool IsOneLine(string? aria, int? win32Style, double height, string text)
    {
        if (aria is not null && aria.Contains("multiline=true", StringComparison.OrdinalIgnoreCase)) return false;
        if (aria is not null && aria.Contains("multiline=false", StringComparison.OrdinalIgnoreCase)) return true;
        if (win32Style is { } style) return (style & EsMultiline) == 0;
        return height is > 0 and <= OneLineHeight && text.TrimEnd('\r', '\n').AsSpan().IndexOfAny('\r', '\n') < 0;
    }

    /// <summary>The tallest one-line box (WinUI's is 32).</summary>
    private const double OneLineHeight = 40;
    private const int GwlStyle = -16;
    private const int EsMultiline = 0x0004;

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

    [LibraryImport("user32.dll")]
    private static partial int GetWindowLongW(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);
}
