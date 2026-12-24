using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Assistant.Bar;
using VoicePc;

namespace Assistant.App.Tests;

/// <summary>Stage 6, step 7: the lines under unsure words in the user's own document. The document is a window of the test's.</summary>
public sealed class BarMarksTests : IAsyncLifetime
{
    private readonly Func<nint, bool> _isInFront = Marks.IsInFront;
    private BarStage _stage = null!;
    private Window _document = null!;
    private nint _handle;
    private volatile bool _inFront = true;

    public Task InitializeAsync()
    {
        _document = Wpf.Run(() =>
        {
            var window = new Window { Width = 500, Height = 300, Left = 100, Top = 100, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            return window;
        });
        _handle = Wpf.Run(() => new WindowInteropHelper(_document).Handle);
        Marks.IsInFront = window => window == _handle && _inFront;
        _stage = new BarStage();
        _stage.Connect();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        Wpf.Run(_document.Close);
        await _stage.DisposeAsync();
        Marks.IsInFront = _isInFront;
    }

    private void Tell(params WordMark[] marks) => _stage.Bar.Post(new WordMarks(MonoClock.Now, marks.Length == 0 ? 0 : _handle, marks));

    private static readonly WordMark Unsure1 = new(Unsure.Yes, 220, 240, 60, 24), Very = new(Unsure.Very, 300, 300, 80, 24);

    private T See<T>(Func<Marks, T> look) => _stage.See(c => look(c.Marks));

    private Task Shown(bool on = true) => BarStage.Until(() => See(m => m.IsShown) == on);

    private (int, int, int, int) Place() => GetWindowRect(See(m => m.Handle), out var at) ? (at.Left, at.Top, at.Right, at.Bottom) : default;

    [Fact]
    public async Task The_lines_are_where_the_words_are_and_only_there()
    {
        Tell(Unsure1, Very);
        await Shown();
        Assert.Equal((220, 240, 381, 325), Place());
        // Only the lines are drawn: dotted under the first word, solid under the other. All in real pixels.
        var (scale, alpha) = See(m =>
        {
            var by = System.Windows.Media.VisualTreeHelper.GetDpi(m.Window).DpiScaleX;
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(161, 85, 96 * by, 96 * by, System.Windows.Media.PixelFormats.Pbgra32);
            picture.Render((System.Windows.Media.Visual)m.Window.Content);
            var pixels = new byte[161 * 85 * 4];
            picture.CopyPixels(pixels, 161 * 4, 0);
            return (by, pixels);
        });
        var dot = (int)Math.Round(MarkLine.Thick * scale);
        Assert.True(Alpha(dot / 2, 23) > 200);
        Assert.Equal(0, Alpha(dot + dot / 2, 23));
        Assert.True(Alpha(2 * dot + dot / 2, 23) > 200);
        Assert.Equal(0, Alpha(dot / 2, 10));
        Assert.All(Enumerable.Range(82, 70), x => Assert.True(Alpha(x, 83) > 200, $"{x}"));
        Assert.Equal(0, Alpha(100, 70));

        int Alpha(int x, int y) => alpha[(y * 161 + x) * 4 + 3];
    }

    /// <summary>The green line under a word that has just been put right is whole, and green in both colours.</summary>
    [Fact]
    public async Task A_word_that_was_put_right_has_a_green_line()
    {
        Tell(Unsure1 with { IsFixed = true });
        await Shown();
        var (color, green) = See(m =>
        {
            var by = System.Windows.Media.VisualTreeHelper.GetDpi(m.Window).DpiScaleX;
            var sheet = (System.Windows.FrameworkElement)m.Window.Content;
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(61, 25, 96 * by, 96 * by, System.Windows.Media.PixelFormats.Pbgra32);
            picture.Render(sheet);
            var pixels = new byte[61 * 25 * 4];
            picture.CopyPixels(pixels, 61 * 4, 0);
            return (Enumerable.Range(3, 54).Select(x => System.Windows.Media.Color.FromArgb(pixels[(23 * 61 + x) * 4 + 3], pixels[(23 * 61 + x) * 4 + 2], pixels[(23 * 61 + x) * 4 + 1], pixels[(23 * 61 + x) * 4])).Distinct().ToList(),
                ((System.Windows.Media.SolidColorBrush)sheet.FindResource("Brush.Status.Success")).Color);
        });
        Assert.Equal([green], color);
    }

    [Fact]
    public async Task Clicks_go_through_it_and_it_is_below_everything_that_is_above_the_document()
    {
        var other = Wpf.Run(() =>
        {
            var window = new Window { Width = 300, Height = 200, Left = 150, Top = 150, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            return new WindowInteropHelper(window).Handle;
        });
        Tell(Unsure1);
        await Shown();
        var marks = See(m => m.Handle);
        Assert.Equal([other, marks, _handle], Order(other, marks, _handle));
        Assert.NotEqual(0, GetWindowLongPtrW(marks, -20) & 0x20); // see-through for the mouse
        Assert.NotEqual(0, GetWindowLongPtrW(marks, -20) & 0x08000000); // and never active
        Assert.False(See(m => m.Window.Topmost));
        Wpf.Run(() => ((Window)HwndSource.FromHwnd(other).RootVisual).Close());

        nint[] Order(params nint[] some)
        {
            var found = new List<nint>();
            for (var window = GetTopWindow(GetDesktop()); window != 0; window = GetWindow(window, 2)) if (some.Contains(window)) found.Add(window);
            return [.. found];
        }
    }

    [Fact]
    public async Task It_goes_when_the_document_moves_or_is_not_in_front_and_when_there_is_nothing_to_mark()
    {
        Tell(Unsure1);
        await Shown();
        _inFront = false;
        await Shown(false);
        Assert.Equal(-32000, Place().Item1);
        // Back in front and unmoved, before the words were looked for again.
        _inFront = true;
        await Shown();

        Wpf.Run(() => _document.Left += 40);
        await Shown(false);
        // The words are somewhere else now.
        Tell(Unsure1 with { X = 300 });
        await Shown();
        Assert.Equal(300, Place().Item1);
        Tell();
        await Shown(false);
        await Task.Delay(120);
        Assert.False(See(m => m.IsShown));
    }

    [Fact]
    public async Task A_document_that_comes_above_it_again_gets_it_above_itself()
    {
        Tell(Unsure1);
        await Shown();
        SetWindowPos(_handle, 0, 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // to the top
        var marks = See(m => m.Handle);
        await BarStage.Until(() => IsAbove(marks, _handle));

        static bool IsAbove(nint window, nint other)
        {
            for (var next = GetWindow(window, 2); next != 0; next = GetWindow(next, 2)) if (next == other) return true;
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Box place);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, int which);

    [DllImport("user32.dll")]
    private static extern nint GetTopWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetWindowLongPtrW(nint window, int which);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint how);

    private nint GetDesktop() => GetAncestor(_handle, 1);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint which);
}
