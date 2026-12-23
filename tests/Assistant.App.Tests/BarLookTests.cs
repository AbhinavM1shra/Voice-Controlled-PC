using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using Assistant.App.Screens;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>
/// Stage 3: the status bar runs in the app's process, on a thread of its own, and must look the same as in the voice console.
/// WPF gives every window in the process the styles in the app's resources that are for "every tip" or "every scroll bar".
/// </summary>
public class BarLookTests
{
    /// <summary>Everything the bar and its panels are made of (src/VoicePc.Bar), and what is inside a scroll viewer and a tip.</summary>
    private static readonly Type[] InTheBar =
    [
        typeof(Window), typeof(ToolTip), typeof(ScrollBar), typeof(ScrollViewer), typeof(RepeatButton), typeof(Thumb), typeof(Track), typeof(Button), typeof(TextBlock), typeof(Border),
        typeof(StackPanel), typeof(DockPanel), typeof(WrapPanel), typeof(UniformGrid), typeof(Grid), typeof(Ellipse), typeof(ContentPresenter),
    ];

    [Fact]
    public void The_app_gives_the_bar_no_styles()
    {
        Wpf.Run(() => { }); // the app is there
        var reached = OnAnotherThread(() => InTheBar.Where(type =>
        {
            var element = (FrameworkElement)Activator.CreateInstance(type)!;
            // From here on WPF has looked for its style.
            element.BeginInit();
            element.EndInit();
            return element.Style is not null;
        }).Select(type => type.Name).ToList());
        Assert.Equal([], reached);
    }

    /// <summary>What the bar doesn't get, our own windows still have.</summary>
    [Theory]
    [InlineData("settings/04-general")]
    [InlineData("settings/16-change-gestures")]
    [InlineData("set-up/01-welcome")]
    public void Our_windows_have_our_scroll_bars_and_tips(string screen) => Wpf.Run(() =>
    {
        var window = WindowFor(screen);
        // Lower than what is in it, so it scrolls.
        (window.MinHeight, window.Height) = (0, 300);
        InWindow(window, () =>
        {
            var bar = Look.All<ScrollBar>(window).First();
            Assert.Equal(12, bar.ActualWidth);
            Assert.NotNull(bar.Style);

            // A tip is not inside the window but in a small one of its own.
            var tip = new ToolTip { Content = "Tip", PlacementTarget = Look.All<Button>(window).First(), Placement = PlacementMode.Bottom, IsOpen = true };
            try
            {
                Stage.Wait();
                Assert.False(tip.HasDropShadow);
                Assert.Equal(Wpf.App.FindResource("Font.Ui"), tip.FontFamily);
                Assert.Same(Wpf.App.FindResource("Brush.Text.Primary"), tip.Foreground);
            }
            finally
            {
                tip.IsOpen = false;
            }
        });
    });

    private static T OnAnotherThread<T>(Func<T> look)
    {
        var done = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(look());
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.GetAwaiter().GetResult();
    }
}
