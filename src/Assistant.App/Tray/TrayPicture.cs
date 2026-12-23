using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Assistant.App.Tray;

/// <summary>What the icon near the clock shows. The shape differs and not only the colour.</summary>
internal enum TrayState
{
    /// <summary>The app's mark.</summary>
    Listening,

    /// <summary>The mark in grey, with a pause sign. Also while it starts: it doesn't listen yet.</summary>
    Paused,

    /// <summary>The mark in red, with an exclamation mark.</summary>
    Wrong,
}

/// <summary>Draws the app's mark as a Windows icon, at the exact size that Windows asks for.</summary>
internal static class TrayPicture
{
    // The mark's own measures (AppMark in the theme): 32 wide, corners of 9, and an icon of 20 made on a grid of 24.
    private const double Mark = 32, Corner = 9, Inside = 20, Grid = 24;

    private static readonly Geometry Exclamation = Geometry.Parse("M10.5,4 h3 v11 h-3 z M10.5,17.5 h3 v3 h-3 z");

    /// <param name="size">In pixels.</param>
    public static BitmapSource Draw(TrayState state, int size)
    {
        var (fill, sign, shape) = state switch
        {
            TrayState.Listening => ("Brush.Primary.Base", "Brush.Primary.OnPrimary", (Geometry)Application.Current.FindResource("Icon.Mic")),
            TrayState.Paused => ("Brush.Text.Tertiary", "Brush.Surface.Container", (Geometry)Application.Current.FindResource("Icon.Pause")),
            _ => ("Brush.Status.Error", "Brush.Surface.Container", Exclamation),
        };
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / Mark, size / Mark));
            dc.DrawRoundedRectangle((Brush)Application.Current.FindResource(fill), null, new Rect(0, 0, Mark, Mark), Corner, Corner);
            dc.PushTransform(new TranslateTransform((Mark - Inside) / 2, (Mark - Inside) / 2));
            dc.PushTransform(new ScaleTransform(Inside / Grid, Inside / Grid));
            dc.DrawGeometry((Brush)Application.Current.FindResource(sign), null, shape);
        }
        var picture = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        picture.Render(drawing);
        // Windows' icons have colours that are not multiplied by their transparency.
        var straight = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        straight.Freeze();
        return straight;
    }

    /// <summary>A Windows icon. Whoever asks for it destroys it. 0: Windows could not make it.</summary>
    public static nint Icon(TrayState state, int size)
    {
        var pixels = new byte[size * size * 4];
        Draw(state, size).CopyPixels(pixels, size * 4, 0);
        // Rows of the mask are whole words. It is not used: the colours have their own transparency.
        var mask = new byte[(size + 15) / 16 * 2 * size];
        var icon = new IconInfo { IsIcon = true, Mask = CreateBitmap(size, size, 1, 1, mask), Color = CreateBitmap(size, size, 1, 32, pixels) };
        try
        {
            return CreateIconIndirect(ref icon);
        }
        finally
        {
            DeleteObject(icon.Mask);
            DeleteObject(icon.Color);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool IsIcon;
        public int X;
        public int Y;
        public nint Mask;
        public nint Color;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateBitmap(int width, int height, uint planes, uint bits, byte[] pixels);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll")]
    private static extern nint CreateIconIndirect(ref IconInfo icon);
}
