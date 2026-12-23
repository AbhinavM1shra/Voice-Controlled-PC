using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Assistant.App.Dialogs;
using Assistant.App.ViewModels;

namespace Assistant.App;

/// <summary>
/// The links of the design: <c>app:Go.To="settings/10-updates"</c> on a button opens that screen, by its file name in
/// design/ui-v8. A screen that is not built yet gives the tip "Not working yet".
/// </summary>
internal static class Go
{
    public static readonly DependencyProperty ToProperty = DependencyProperty.RegisterAttached("To", typeof(string), typeof(Go), new PropertyMetadata(null, (o, e) =>
    {
        if (o is not ButtonBase button) return;
        if (e.OldValue is null) button.Click += OnClick;
        if (e.NewValue is null) button.Click -= OnClick;
    }));

    public static string? GetTo(DependencyObject o) => (string?)o.GetValue(ToProperty);
    public static void SetTo(DependencyObject o, string? value) => o.SetValue(ToProperty, value);

    private static void OnClick(object sender, RoutedEventArgs e)
    {
        var button = (ButtonBase)sender;
        if (!Open(button, GetTo(button)!)) NotYet.Show(button);
    }

    private static bool Open(DependencyObject from, string screen)
    {
        DependencyObject? parent = from;
        while (parent is not null and not MainView) parent = VisualTreeHelper.GetParent(parent);
        if (parent is not MainView main) return false;
        if (main.Shell.Open(screen)) return true;

        DialogView? view = screen switch
        {
            "settings/16-change-gestures" => new GesturesView { DataContext = new GesturesViewModel(main.Shell.App) },
            "settings/17-about" => new AboutView { DataContext = new AboutViewModel(main.Shell.App) },
            _ => null,
        };
        if (view is not null) DialogWindow.Show(from, screen, view);
        return view is not null;
    }
}
