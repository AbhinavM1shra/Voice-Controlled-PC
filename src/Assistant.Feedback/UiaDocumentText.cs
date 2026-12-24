using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core;
using FlaUI.Core.Patterns;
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

    private const int NearTheStart = 200;
    private static readonly TimeSpan CallWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UiaTimeout = TimeSpan.FromSeconds(1);

    private readonly BlockingCollection<Action<UIA3Automation>> _work = new();

    public UiaDocumentText() : this(null) { }

    /// <param name="before">For the tests: first thing on its thread, such as moving it to their desktop.</param>
    internal UiaDocumentText(Action? before)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            before?.Invoke();
            Loop(ready);
        }) { IsBackground = true, Name = "Assistant.Feedback UI Automation" };
        thread.SetApartmentState(ApartmentState.MTA); // UIA clients are meant to run in the MTA
        thread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    public DocumentRead? ReadFocused() => Run(automation => automation.FocusedElement() is { } focused ? Read(focused) : null);

    /// <summary>For the tests: the field in this window, whoever has the keyboard. On their desktop nothing has.</summary>
    internal DocumentRead? ReadWindow(nint window) => Run(automation =>
        automation.FromHandle(window) is { } element ? Read(element.Patterns.Text.IsSupported ? element : element.FindFirstDescendant(c => c.ByControlType(ControlType.Edit)) ?? element) : null);

    private static DocumentRead Read(AutomationElement focused)
    {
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
    }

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
        if (expected.Length == 0 || ((AutomationElement)element).Patterns.Text.PatternOrDefault is not { } pattern) return false;
        if (RangeOf(pattern, start, expected) is not { } range) return false;
        range.Select();
        return Soon(() => pattern.GetSelection() is { Length: > 0 } now && now[0].GetText(expected.Length + 1) == expected);
    });

    /// <summary>A browser does what it is asked a moment later (Edge, 24 Dec 2026).</summary>
    private static bool Soon(Func<bool> done)
    {
        for (var waited = Stopwatch.StartNew(); !done(); Thread.Sleep(10))
            if (waited.ElapsedMilliseconds > 400) return false;
        return true;
    }

    public bool PutCaret(object element, int start, int length) => Run(_ =>
    {
        if (start < 0 || length < 0 || ((AutomationElement)element).Patterns.Text.PatternOrDefault is not { } pattern) return false;
        var range = From(pattern, start, length);
        if (LengthBefore(pattern, range, start) != start) return false;
        range.Select();
        // Not every app can put a caret somewhere.
        return Soon(() => pattern.GetSelection() is { Length: > 0 } now && LengthBefore(pattern, now[0], start) == start && now[0].GetText(length + 1).Length == length);
    });

    public bool Focus(object element) => Run(_ =>
    {
        ((AutomationElement)element).FrameworkAutomationElement.SetFocus();
        return true;
    });

    public IReadOnlyList<ScreenBox>? Places(object element, int start, string expected) => Run(_ =>
        ((AutomationElement)element).Patterns.Text.PatternOrDefault is { } pattern && RangeOf(pattern, start, expected) is { } range
            ? range.GetBoundingRectangles().Select(b => new ScreenBox(b.X, b.Y, b.Width, b.Height)).Where(b => b is { Width: > 0, Height: > 0 }).ToList() : null);

    public IHeldWords? Hold(object element, IReadOnlyList<(int Start, string Text)> words) => Run(_ =>
    {
        var field = (AutomationElement)element;
        if (words.Count == 0 || field.Patterns.Text.PatternOrDefault is not { } pattern) return null;
        var ranges = new List<ITextRange>();
        ITextRange? before = null;
        var end = 0;
        foreach (var (start, text) in words)
        {
            ITextRange range;
            if (before is not null && start >= end && start - end <= NearTheStart)
            {
                // From the word before it, when that is only a few characters.
                range = before.Clone();
                range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
                if (start > end)
                {
                    range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, start - end);
                    range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
                }
                range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, text.Length);
            }
            else range = From(pattern, start, text.Length);
            // Never a guess: exactly this text, exactly there.
            if (range.GetText(text.Length + 1) != text || LengthBefore(pattern, range, start) != start) return null;
            ranges.Add(range);
            (before, end) = (range, start + text.Length);
        }
        return new Held(this, field, ranges);
    });

    private sealed class Held : IHeldWords
    {
        private readonly UiaDocumentText _of;
        private readonly AutomationElement _field;
        private readonly List<ITextRange> _ranges;
        private readonly List<ScreenBox[]> _seen;
        private readonly ScreenBox _box;

        /// <summary>On the thread of UI Automation.</summary>
        public Held(UiaDocumentText of, AutomationElement field, List<ITextRange> ranges)
        {
            (_of, _field, _ranges) = (of, field, ranges);
            _box = Box(field);
            _seen = [.. ranges.Select(Look)];
            Boxes = [.. _seen.Select(boxes => boxes.Length > 0 && boxes.All(IsInside) ? boxes : [])];
        }

        public IReadOnlyList<IReadOnlyList<ScreenBox>> Boxes { get; }

        public bool IsStill() => _of.Run(_ =>
        {
            if (Box(_field) != _box) return false;
            // The first and the last that are to be seen; when none is, any of them can come into view.
            var (first, last) = (_seen.FindIndex(s => s.Length > 0), _seen.FindLastIndex(s => s.Length > 0));
            var which = first < 0 ? Enumerable.Range(0, _ranges.Count) : first == last ? [first] : (IEnumerable<int>)[first, last];
            return which.All(i => Look(_ranges[i]).SequenceEqual(_seen[i]));
        });

        private static ScreenBox[] Look(ITextRange range) =>
            [.. range.GetBoundingRectangles().Select(b => new ScreenBox(b.X, b.Y, b.Width, b.Height)).Where(b => b is { Width: > 0, Height: > 0 })];

        private static ScreenBox Box(AutomationElement field) => field.Properties.BoundingRectangle.ValueOrDefault is var b ? new(b.X, b.Y, b.Width, b.Height) : default;

        // Some apps also tell the places of words that are scrolled out of their box.
        private bool IsInside(ScreenBox word) =>
            word.X >= _box.X - 1 && word.Y >= _box.Y - 1 && word.X + word.Width <= _box.X + _box.Width + 1 && word.Y + word.Height <= _box.Y + _box.Height + 1;
    }

    /// <summary>The range with exactly this text at this place; null: the text there is another one (character moves and text indices can differ).</summary>
    private static ITextRange? RangeOf(ITextPattern pattern, int start, string expected)
    {
        if (start < 0) return null;
        var range = From(pattern, start, expected.Length);
        return range.GetText(expected.Length + 1) == expected && LengthBefore(pattern, range, start) == start ? range : null;
    }

    /// <summary>
    /// Counting characters is slow in some apps: 1.2 s for 20,000 in a WPF box (24 Dec 2026). What was dictated is near the caret, so further into a text it
    /// is counted from there. Where it ends up is checked in any case.
    /// </summary>
    private static ITextRange From(ITextPattern pattern, int start, int length)
    {
        var range = pattern.DocumentRange.Clone();
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        var move = start;
        if (start > NearTheStart && pattern.GetSelection() is { Length: > 0 } now && LengthBefore(pattern, now[0], MaxChars) is var caret && Math.Abs(start - caret) < start)
        {
            (range, move) = (now[0].Clone(), start - caret);
            range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        }
        if (move > 0)
        {
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, move);
            range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        }
        else if (move < 0)
        {
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, move);
            range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        }
        if (length > 0) range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, length);
        return range;
    }

    /// <summary>How much text there is before the range; at most one more than <paramref name="expected"/>.</summary>
    private static int LengthBefore(ITextPattern pattern, ITextRange range, int expected)
    {
        var before = pattern.DocumentRange.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        return before.GetText(expected + 1).Length;
    }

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

    // FlaUI makes a Win32Exception of some of an app's own failures (a rich text box that is just scrolling: E_UNEXPECTED).
    private static bool Expected(Exception e) => e is COMException or System.ComponentModel.Win32Exception or ElementNotAvailableException or TimeoutException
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
