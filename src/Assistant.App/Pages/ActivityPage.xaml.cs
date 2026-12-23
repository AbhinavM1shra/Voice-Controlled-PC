using System.Windows;
using System.Windows.Controls;
using Assistant.App.ViewModels;

namespace Assistant.App.Pages;

/// <summary>Activity: what was said and done, and how long that list is kept.</summary>
public partial class ActivityPage : SettingsPage
{
    private double _height;

    public ActivityPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not ActivityViewModel activity) return;
            activity.Changing += () => _height = Scroller?.ExtentHeight ?? 0;
            activity.HasChanged += StayWhereItIs;
            activity.IsReading = () => IsVisible && Scroller is { VerticalOffset: > 0 };
        };
    }

    private ScrollViewer? Scroller => GetTemplateChild("Scroller") as ScrollViewer;

    // New lines come at the top. Who has scrolled down goes on reading at the same place.
    private void StayWhereItIs()
    {
        if (Scroller is not { VerticalOffset: > 0 } scroller || !IsVisible) return;
        var offset = scroller.VerticalOffset;
        scroller.UpdateLayout();
        // "Show more" and a search make it longer or shorter at the bottom.
        if (((ActivityViewModel)DataContext).IsNewsAtTheTop) scroller.ScrollToVerticalOffset(offset + scroller.ExtentHeight - _height);
    }

    // Not on a click: a screen reader and "click keep this list" turn the switch without one.
    private void OnKeep(object sender, RoutedEventArgs e)
    {
        var toggle = (CheckBox)sender;
        if (DataContext is not ActivityViewModel activity || toggle.IsChecked == activity.Keep.IsOn) return; // it only shows what is so already
        // Outside of this event, because it can open a window that asks.
        Dispatcher.BeginInvoke(() => toggle.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, activity.SetKeep(this, toggle.IsChecked == true)));
    }
}
