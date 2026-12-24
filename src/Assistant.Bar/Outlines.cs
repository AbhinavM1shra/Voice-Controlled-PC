using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Assistant.Bar;

/// <summary>A blue line around a control of another app. Every click goes through it, also through its middle.</summary>
internal sealed class OutlineWindow : Window
{
    /// <summary>From the control to the outer edge, in the design's pixels: a halo of 4 and a line of 3, and then 5 free around the button of a question, or 1 around what can be chosen.</summary>
    internal const double Around = 12, Near = 8;

    public OutlineWindow(ResourceDictionary look)
    {
        Title = "";
        Resources = look;
        (WindowStyle, ResizeMode, AllowsTransparency, Background) = (WindowStyle.None, ResizeMode.NoResize, true, Brushes.Transparent);
        (ShowActivated, ShowInTaskbar, Topmost, Focusable, IsHitTestVisible) = (false, false, true, false, false);
        (SizeToContent, WindowStartupLocation, UseLayoutRounding) = (SizeToContent.Manual, WindowStartupLocation.Manual, true);
        Content = Draw();
        SourceInitialized += (_, _) => Native.NeverActivate(new WindowInteropHelper(this).Handle, clicksGoThrough: true);
    }

    /// <summary>The design's two lines, for the pictures too.</summary>
    public static FrameworkElement Draw()
    {
        var halo = new Border { BorderThickness = new Thickness(4), CornerRadius = new CornerRadius(12) };
        halo.SetResourceReference(Border.BorderBrushProperty, "Brush.Overlay.Halo");
        var line = new Border { BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(8), Margin = new Thickness(4) };
        line.SetResourceReference(Border.BorderBrushProperty, "Brush.Overlay.Line");
        return new Grid { Children = { halo, line } };
    }

    /// <summary>Around this place on the screen, whichever screen that is.</summary>
    public void Put(OnScreen place, double around)
    {
        var scale = Native.ScaleAt(place.X + place.Width / 2, place.Y + place.Height / 2);
        var wide = (int)Math.Round(around * scale);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        Show();
        Native.Place(handle, place.X - wide, place.Y - wide, place.Width + 2 * wide, place.Height + 2 * wide);
    }
}

/// <summary>
/// The outlines that belong to a question. They stay on what they show: when its window moves, closes, or another one comes in front of it, they go.
/// </summary>
internal sealed class Outlines : IDisposable
{
    private readonly ResourceDictionary _look;
    private readonly List<OutlineWindow> _windows = [];
    private readonly DispatcherTimer _watch;
    private IReadOnlyList<OnScreen> _places = [];
    private (int, int, int, int)? _where;

    public Outlines(ResourceDictionary look)
    {
        _look = look;
        _watch = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _watch.Tick += (_, _) =>
        {
            if (IsStillThere()) return;
            Clear();
            Gone?.Invoke();
        };
    }

    /// <summary>What they were around has moved or is covered.</summary>
    public event Action? Gone;

    /// <summary>They are on the screen.</summary>
    public bool AreShown => _places.Count > 0;

    /// <summary>For the pictures and the tests: the windows that are there.</summary>
    internal IReadOnlyList<OutlineWindow> Windows => _windows;

    /// <summary>False: the place is not one to draw at any more.</summary>
    public bool Show(IReadOnlyList<OnScreen> places, double around = OutlineWindow.Around)
    {
        if (places.Count == 0)
        {
            Clear();
            return false;
        }
        if (places.SequenceEqual(_places)) return true;
        _places = places;
        _where = Native.WhereIs(places[0].Window);
        if (!IsStillThere())
        {
            Clear();
            return false;
        }
        while (_windows.Count < places.Count) _windows.Add(new OutlineWindow(_look));
        for (var i = 0; i < _windows.Count; i++)
        {
            if (i < places.Count) _windows[i].Put(places[i], around);
            else _windows[i].Hide();
        }
        _watch.Start();
        return true;
    }

    public void Clear()
    {
        _watch.Stop();
        _places = [];
        foreach (var window in _windows) window.Hide();
    }

    // The windows of this program over it don't count: they are the bar and its cards.
    private bool IsStillThere() => _places.Count > 0 && _where is not null && Native.WhereIs(_places[0].Window) == _where && IsInFront(_places[0].Window);

    /// <summary>A try on a real screen can put something else here, so that it never takes the keyboard from whoever uses the PC.</summary>
    internal static Func<nint, bool> IsInFront { get; set; } = Native.IsInFront;

    public void Dispose()
    {
        Clear();
        foreach (var window in _windows) window.Close();
        _windows.Clear();
    }
}
