using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Assistant.App;

/// <summary>
/// For buttons with nothing behind them in this stage: <c>app:NotYet.Tip="True"</c> shows "Not working yet" under the button
/// for two seconds when it is clicked.
/// </summary>
internal static class NotYet
{
    public const string Words = "Not working yet";

    public static readonly DependencyProperty TipProperty = DependencyProperty.RegisterAttached("Tip", typeof(bool), typeof(NotYet), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not ButtonBase button) return;
        if ((bool)e.NewValue) button.Click += Show;
        else button.Click -= Show;
    }));

    public static bool GetTip(DependencyObject o) => (bool)o.GetValue(TipProperty);
    public static void SetTip(DependencyObject o, bool value) => o.SetValue(TipProperty, value);

    /// <summary>The tip that is open now, if any.</summary>
    public static ToolTip? Current { get; private set; }

    private static void Show(object sender, RoutedEventArgs e)
    {
        if (Current is not null) Current.IsOpen = false;
        var tip = Current = new ToolTip { Content = Words, PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom, IsOpen = true };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            tip.IsOpen = false;
            if (Current == tip) Current = null;
        };
        timer.Start();
    }
}
