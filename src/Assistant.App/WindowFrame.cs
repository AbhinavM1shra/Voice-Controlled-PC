using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>
/// What a window with our own title bar needs. WindowChrome does most of it: dragging, double-click, snapping, and the
/// corners and shadow that Windows draws. This adds the three things it leaves out: a maximised window that stays inside
/// the screen, Windows' snap menu on the maximise button, and an outer line that is dark when the app is dark.
/// </summary>
internal sealed class WindowFrame
{
    private readonly Window _window;
    private readonly FrameworkElement _content;
    private readonly TitleBar _bar;
    private HwndSource? _source;
    private bool _isDown;

    private WindowFrame(Window window, FrameworkElement content, TitleBar bar)
    {
        (_window, _content, _bar) = (window, content, bar);
        OurWindow.Style(window);
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = (double)window.FindResource("Size.TitleBar"),
            ResizeBorderThickness = window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ? default : SystemParameters.WindowResizeBorderThickness,
            CornerRadius = default,
            // Not zero, or Windows draws no shadow.
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            UseAeroCaptionButtons = false,
        });
        window.SourceInitialized += (_, _) => Start();
        window.StateChanged += (_, _) => FitState();
        window.DpiChanged += (_, _) => FitState();
        window.Closed += (_, _) =>
        {
            if (Application.Current is App app) app.Theme.Changed -= OnThemeChanged;
        };
    }

    /// <summary>Call this before the window is shown, and after its ResizeMode is set.</summary>
    /// <param name="content">Everything in the window.</param>
    /// <param name="bar">The title bar inside it.</param>
    public static void Attach(Window window, FrameworkElement content, TitleBar bar) => _ = new WindowFrame(window, content, bar);

    /// <summary>How far Windows puts the edges of a maximised window outside the screen, in WPF's units.</summary>
    public static Thickness OutsideScreen(double dpi)
    {
        double border = GetSystemMetricsForDpi(PaddedBorder, (uint)dpi);
        var (x, y) = ((GetSystemMetricsForDpi(FrameWidth, (uint)dpi) + border) * 96 / dpi, (GetSystemMetricsForDpi(FrameHeight, (uint)dpi) + border) * 96 / dpi);
        return new Thickness(x, y, x, y);
    }

    private void Start()
    {
        _source = (HwndSource)PresentationSource.FromVisual(_window);
        _source.AddHook(Listen);
        FitState();
        PaintLine();
        if (Application.Current is App app) app.Theme.Changed += OnThemeChanged;
    }

    private void FitState()
    {
        _content.Margin = _window.WindowState == WindowState.Maximized ? OutsideScreen(VisualTreeHelper.GetDpi(_window).PixelsPerInchX) : default;
        _bar.ShowState(_window.WindowState);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => PaintLine();

    private void PaintLine()
    {
        var dark = Application.Current is App { Theme.Current: ColorSet.Dark } ? 1 : 0;
        _ = DwmSetWindowAttribute(_source!.Handle, UseDarkMode, ref dark, sizeof(int));
    }

    // Windows 11 opens its snap menu when we say that the pointer is over "the maximise button". From then on Windows
    // sends the mouse to the frame and not to WPF, so the pointer-over look and the click have to be done here.
    private nint Listen(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case HitTest when IsOverMaximise(lParam):
                handled = true;
                return MaximiseButton;
            case FrameMouseMove:
                SetHot(wParam == MaximiseButton);
                break;
            case FrameMouseLeave or MouseMove:
                SetHot(false);
                break;
            case FrameButtonDown or FrameDoubleClick when wParam == MaximiseButton:
                // Without this Windows draws its own old button there.
                _isDown = handled = true;
                break;
            case FrameButtonUp when wParam == MaximiseButton:
                handled = true;
                if (_isDown) _bar.MaximiseButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                _isDown = false;
                break;
        }
        return 0;
    }

    private bool IsOverMaximise(nint lParam)
    {
        if (!_bar.MaximiseButton.IsVisible) return false;
        // Two signed 16-bit numbers: a second screen can be left of or above the first one.
        var point = _bar.MaximiseButton.PointFromScreen(new Point((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF)));
        return new Rect(_bar.MaximiseButton.RenderSize).Contains(point);
    }

    private void SetHot(bool hot)
    {
        if (Ui.GetIsHot(_bar.MaximiseButton) == hot) return;
        Ui.SetIsHot(_bar.MaximiseButton, hot);
        if (!hot)
        {
            _isDown = false;
            return;
        }
        // Windows only tells that the pointer left the frame when it is asked to.
        var track = new TrackMouse { Size = Marshal.SizeOf<TrackMouse>(), Flags = TrackLeave | TrackFrame, Window = _source!.Handle };
        TrackMouseEvent(ref track);
    }

    private const int HitTest = 0x84, MaximiseButton = 9;
    private const int FrameMouseMove = 0xA0, FrameButtonDown = 0xA1, FrameButtonUp = 0xA2, FrameDoubleClick = 0xA3, FrameMouseLeave = 0x2A2, MouseMove = 0x200;
    private const int FrameWidth = 32, FrameHeight = 33, PaddedBorder = 92;
    private const int UseDarkMode = 20;
    private const uint TrackLeave = 2, TrackFrame = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouse
    {
        public int Size;
        public uint Flags;
        public nint Window;
        public uint HoverTime;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TrackMouse track);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
