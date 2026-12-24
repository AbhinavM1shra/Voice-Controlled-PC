using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Assistant.Bar;

/// <summary>Draws the lines under words, whose places are in real pixels.</summary>
internal sealed class MarkSheet : FrameworkElement
{
    public static readonly DependencyProperty UnsureProperty = Brush("Unsure"), VeryProperty = Brush("Very"), FixedProperty = Brush("Fixed");

    private IReadOnlyList<WordMark> _marks = [];
    private Point _corner;

    public MarkSheet()
    {
        IsHitTestVisible = false;
        SetResourceReference(UnsureProperty, "Brush.Status.Warning");
        SetResourceReference(VeryProperty, "Brush.Status.Error");
        SetResourceReference(FixedProperty, "Brush.Status.Success");
    }

    /// <param name="corner">Where the sheet's own corner is on the screen.</param>
    public void Show(IReadOnlyList<WordMark> marks, Point corner)
    {
        (_marks, _corner) = (marks, corner);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        foreach (var mark in _marks)
        {
            // At the lower edge of the word's box, as in the design; the box has room below the letters.
            var (left, top, right) = ((mark.X - _corner.X) / scale, (mark.Y + mark.Height - _corner.Y) / scale - MarkLine.Thick, (mark.X + mark.Width - _corner.X) / scale);
            var solid = mark.IsFixed || mark.Unsure == Unsure.Very;
            var brush = (Brush?)GetValue(mark.IsFixed ? FixedProperty : solid ? VeryProperty : UnsureProperty);
            for (var x = left; x < right; x += solid ? right - left : 2 * MarkLine.Thick)
                drawing.DrawRectangle(brush, null, new Rect(x, top, Math.Min(solid ? right - left : MarkLine.Thick, right - x), MarkLine.Thick));
        }
    }

    private static DependencyProperty Brush(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(MarkSheet), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
}

/// <summary>
/// The marks under the unsure words of the document in front: a window that lets every click through. It is directly above the document's window and below
/// all others, so it is never drawn over another one. When the document moves or is no longer in front it goes at once, before anybody has asked the app
/// where the words are now.
/// </summary>
internal sealed class Marks : IDisposable
{
    /// <summary>Far from every screen. It waits and is drawn there, so that it comes with its new lines and never with the old ones.</summary>
    private const int Away = -32000;

    private readonly Window _window;
    private readonly MarkSheet _sheet = new();
    private readonly DispatcherTimer _watch;
    private WordMarks? _marks;
    private (int, int, int, int)? _where;
    private (int X, int Y, int Width, int Height) _place;

    public Marks(ResourceDictionary look)
    {
        _window = new Window
        {
            Title = "", Resources = look, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowActivated = false, ShowInTaskbar = false, Topmost = false, Focusable = false, IsHitTestVisible = false,
            SizeToContent = SizeToContent.Manual, WindowStartupLocation = WindowStartupLocation.Manual, Content = _sheet,
            Left = Away, Top = Away, Width = 1, Height = 1,
        };
        _window.SourceInitialized += (_, _) => Native.NeverActivate(Handle, clicksGoThrough: true);
        _watch = new DispatcherTimer(DispatcherPriority.Send, Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        _watch.Tick += (_, _) => Look();
    }

    internal Window Window => _window;

    internal nint Handle => new WindowInteropHelper(_window).Handle;

    /// <summary>They are on the screen.</summary>
    internal bool IsShown { get; private set; }

    /// <summary>The tests' desktop has no window in front.</summary>
    internal static Func<nint, bool> IsInFront { get; set; } = window => Native.Foreground() == window;

    public void Show(WordMarks marks)
    {
        _marks = marks.Marks.Count > 0 ? marks : null;
        if (_marks is null)
        {
            _watch.Stop();
            Go();
            return;
        }
        _where = Native.WhereIs(marks.Window);
        var (left, top) = (marks.Marks.Min(m => m.X), marks.Marks.Min(m => m.Y));
        var (right, bottom) = (marks.Marks.Max(m => m.X + m.Width), marks.Marks.Max(m => m.Y + m.Height));
        _place = ((int)Math.Floor(left), (int)Math.Floor(top), (int)Math.Ceiling(right) - (int)Math.Floor(left) + 1, (int)Math.Ceiling(bottom) - (int)Math.Floor(top) + 1);
        Go();
        if (Handle == 0) _window.Show();
        Native.Place(Handle, Away, Away, _place.Width, _place.Height);
        _sheet.Show(marks.Marks, new Point(_place.X, _place.Y));
        // By the next look it is drawn.
        _watch.Stop();
        _watch.Start();
    }

    /// <summary>Only while the document is in front and hasn't moved, and only directly above it.</summary>
    private void Look()
    {
        if (_marks is not { } marks) return;
        if (_where is null || !IsInFront(marks.Window) || Native.WhereIs(marks.Window) != _where)
        {
            Go();
            return;
        }
        if (IsShown && Native.IsDirectlyAbove(Handle, marks.Window)) return;
        IsShown = Native.PutAbove(Handle, marks.Window, _place.X, _place.Y);
        if (!IsShown) Go();
    }

    private void Go()
    {
        IsShown = false;
        Native.Move(Handle, (Away, Away));
    }

    public void Dispose()
    {
        _watch.Stop();
        _window.Close();
    }
}
