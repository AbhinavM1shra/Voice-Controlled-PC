using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Assistant.Theme;

namespace Assistant.App.Screens;

/// <summary>
/// --screens: draws every built screen to PNG files, without showing a window. Next to each picture it puts a second one
/// with the design on the left and ours on the right, when design/ui-v8 is found.
/// </summary>
internal static class Pictures
{
    private const int Header = 32, Gap = 24;

    /// <summary>Draws the screens that are built into <paramref name="folder"/> and returns how many pictures were made.</summary>
    /// <param name="percent">100 for the design's own size, 150 for a screen set to 150%.</param>
    public static int Save(IReadOnlyList<Screen> screens, ThemeManager theme, string folder, int percent, Action<string> say)
    {
        var design = FindDesign();
        if (design is null) say("design/ui-v8 was not found, so there are no pictures with the design next to ours.");
        var count = 0;
        foreach (var screen in screens.Where(s => s.IsBuilt))
        {
            foreach (var appearance in screen.IsSheet ? [Appearance.Light] : (Appearance[])[Appearance.Light, Appearance.Dark])
            {
                var name = screen.IsSheet ? screen.Name : $"{screen.Name}.{appearance.ToString().ToLowerInvariant()}";
                theme.Appearance = appearance;
                var ours = Draw(screen, percent / 100.0);
                Save(ours, Path.Combine(folder, name + ".png"));
                count++;
                if (design is null || Path.Combine(design, name + ".png") is not { } file || !File.Exists(file)) continue;
                Save(NextToEachOther(Load(file), ours, percent / 100.0), Path.Combine(folder, name + ".compare.png"));
            }
            say(screen.Name);
        }
        var missing = screens.Count(s => !s.IsBuilt);
        if (missing > 0) say($"Not built yet: {missing} screens.");
        return count;
    }

    /// <summary>One screen as a picture. The theme must be set before, because the brushes are looked up while drawing.</summary>
    public static BitmapSource Draw(Screen screen, double scale)
    {
        using var stage = new Stage(screen.Draw!(), screen.Width, screen.Height, scale);
        var picture = new RenderTargetBitmap((int)Math.Round(screen.Width * scale), (int)Math.Round(screen.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(stage.View);
        picture.Freeze();
        return picture;
    }

    /// <summary>The design folder, looked for upwards from the program and from the current folder.</summary>
    public static string? FindDesign()
    {
        foreach (var start in (string[])[AppContext.BaseDirectory, Environment.CurrentDirectory])
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (Path.Combine(dir.FullName, "design", "ui-v8") is var path && Directory.Exists(path)) return path;
        return null;
    }

    private static BitmapSource Load(string file)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(Path.GetFullPath(file));
        image.EndInit();
        return image;
    }

    private static BitmapSource NextToEachOther(BitmapSource design, BitmapSource ours, double scale)
    {
        double width = design.PixelWidth * scale, height = Math.Max(design.PixelHeight * scale, ours.PixelHeight);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, width + Gap + ours.PixelWidth, height + Header));
            Words("Design", 8);
            Words("Ours", width + Gap + 8);
            dc.DrawImage(design, new Rect(0, Header, width, design.PixelHeight * scale));
            dc.DrawImage(ours, new Rect(width + Gap, Header, ours.PixelWidth, ours.PixelHeight));

            void Words(string text, double left) => dc.DrawText(
                new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 16, Brushes.White, 1), new Point(left, 5));
        }
        var both = new RenderTargetBitmap((int)Math.Round(width) + Gap + ours.PixelWidth, (int)Math.Round(height) + Header, 96, 96, PixelFormats.Pbgra32);
        both.Render(drawing);
        both.Freeze();
        return both;
    }

    private static void Save(BitmapSource picture, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(picture));
        using var file = File.Create(path);
        png.Save(file);
    }
}

/// <summary>
/// Holds a view in a window that is never shown, so it is laid out, bound and loaded like on a real screen. The view is
/// laid out for the scale that was asked for, whatever this PC's own scale is.
/// </summary>
internal sealed class Stage : IDisposable
{
    private readonly HwndSource _window;

    public Stage(FrameworkElement view, double width, double height, double scale = 1)
    {
        View = view;
        OurWindow.Style(view);
        _window = new HwndSource(new HwndSourceParameters("Pictures", 1, 1) { WindowStyle = 0 }) { SizeToContent = SizeToContent.Manual };
        VisualTreeHelper.SetRootDpi(view, new DpiScale(scale, scale));
        _window.RootVisual = view;
        VisualTreeHelper.SetRootDpi(view, new DpiScale(scale, scale));
        Resize(width, height);
    }

    /// <summary>Lays the view out again for another size.</summary>
    public void Resize(double width, double height)
    {
        Arrange();
        Wait();
        Arrange();

        void Arrange()
        {
            View.Measure(new Size(width, height));
            View.Arrange(new Rect(0, 0, width, height));
            View.UpdateLayout();
        }
    }

    public FrameworkElement View { get; }

    /// <summary>Lets everything that waits its turn happen first: bindings, layout, Loaded.</summary>
    public static void Wait() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    public void Dispose() => _window.Dispose();
}
