using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>
/// For buttons with nothing behind them in this stage: <c>app:NotYet.Tip="True"</c> shows "Not working yet" under the button
/// for two seconds when it is clicked. <c>app:NotYet.WithoutCommand="True"</c> is for a button that has a command only in the real
/// app: it shows the same while there is none.
/// </summary>
internal static class NotYet
{
    public const string Words = "Not working yet";

    public static readonly DependencyProperty TipProperty = DependencyProperty.RegisterAttached("Tip", typeof(bool), typeof(NotYet), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not ButtonBase button) return;
        if ((bool)e.NewValue) button.Click += OnClick;
        else button.Click -= OnClick;
    }));

    public static readonly DependencyProperty WithoutCommandProperty = DependencyProperty.RegisterAttached("WithoutCommand", typeof(bool), typeof(NotYet), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not ButtonBase button) return;
        button.Click += (_, _) =>
        {
            if (button.Command is null) Show(button);
        };
    }));

    public static bool GetWithoutCommand(DependencyObject o) => (bool)o.GetValue(WithoutCommandProperty);
    public static void SetWithoutCommand(DependencyObject o, bool value) => o.SetValue(WithoutCommandProperty, value);

    public static bool GetTip(DependencyObject o) => (bool)o.GetValue(TipProperty);
    public static void SetTip(DependencyObject o, bool value) => o.SetValue(TipProperty, value);

    /// <summary>How a tip is opened. The tests put something else here, so that no tips appear on the screen.</summary>
    internal static Action<ToolTip> Open
    {
        get => Assistant.App.Tip.Open;
        set => Assistant.App.Tip.Open = value;
    }

    /// <summary>The tip that is open now, if any.</summary>
    public static ToolTip? Current => Assistant.App.Tip.Current;

    private static void OnClick(object sender, RoutedEventArgs e) => Show((UIElement)sender);

    public static void Show(UIElement button) => Assistant.App.Tip.Show(button, Words);
}

/// <summary>A few words under a button for two seconds, which a screen reader says, too: "Copied".</summary>
internal static class Tip
{
    internal static Action<ToolTip> Open { get; set; } = tip => tip.IsOpen = true;

    public static ToolTip? Current { get; private set; }

    public static void Show(UIElement button, string words)
    {
        if (Current is not null) Current.IsOpen = false;
        var tip = Current = new ToolTip { Content = words, PlacementTarget = button, Placement = PlacementMode.Bottom };
        Open(tip);
        Announce.Say(button, words);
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
