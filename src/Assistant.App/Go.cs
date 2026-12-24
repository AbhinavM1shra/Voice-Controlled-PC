using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Assistant.App.Dialogs;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;

namespace Assistant.App;

/// <summary>
/// The links of the design: <c>app:Go.To="settings/10-updates"</c> on a button opens that screen, by its file name in
/// design/ui-v8. A screen that is not built yet gives the tip "Not working yet". A button that has a command does that.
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
        if (button.Command is not null) return;
        if (!Open(button, GetTo(button)!)) NotYet.Show(button);
    }

    private static bool Open(DependencyObject from, string screen)
    {
        DependencyObject? parent = from;
        while (parent is not null and not MainView and not SetUpView) parent = VisualTreeHelper.GetParent(parent);
        return parent switch
        {
            MainView main => OpenFromMain(from, main.Shell, screen),
            SetUpView setUp => OpenFromSetUp(setUp, screen, isOther: from == setUp.Other),
            _ => false,
        };
    }

    private static bool OpenFromMain(DependencyObject from, ShellViewModel shell, string screen)
    {
        if (shell.Open(screen)) return true;
        if (screen.StartsWith("set-up", StringComparison.Ordinal) || screen.StartsWith("face-and-hands/", StringComparison.Ordinal))
        {
            if (ScreenList.Find(screen) is not { IsBuilt: true }) return false;
            SetUpWindow.Show(from, shell.SetUpAt(screen));
            return true;
        }

        DialogView? view = screen switch
        {
            "settings/16-change-gestures" => new GesturesView { DataContext = new GesturesViewModel(shell.Settings.Gestures) },
            GestureGuideView.Screen => new GestureGuideView { DataContext = new GestureGuideViewModel(shell.Settings, isReal: !shell.Voice.IsPretend) },
            "settings/17-about" => new AboutView { DataContext = new AboutViewModel(shell.App, !shell.Voice.IsPretend) },
            _ => null,
        };
        if (view is not null) DialogWindow.Show(from, screen, view);
        return view is not null;
    }

    private static bool OpenFromSetUp(SetUpView setUp, string screen, bool isOther)
    {
        setUp.SetUp.IsLeftByOther = isOther;
        if (setUp.SetUp.Go(screen)) return true;
        if (screen != MainView.Home) return false;
        // Without a window there is nothing to close: that is a picture or a test.
        (Window.GetWindow(setUp) as SetUpWindow)?.GoHome();
        return true;
    }
}
