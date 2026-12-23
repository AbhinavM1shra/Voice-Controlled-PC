using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.Dialogs;

/// <summary>A short name for an app: chooses the app from a list with a search, and what to say for it. It is not in the design.</summary>
public partial class AppNameView : DialogView
{
    public AppNameView() => InitializeComponent();

    internal static Size Size => new(560, 600);

    // The keyboard stays in the box, as in the search of the settings.
    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.Up)) return;
        var view = (AppNameViewModel)DataContext;
        view.Move(e.Key == Key.Down ? 1 : -1);
        // A screen reader doesn't notice this by itself.
        if (view.Selected is { } app) Announce.Say(Search, app);
        e.Handled = true;
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Apps.SelectedItem is { } app) Apps.ScrollIntoView(app);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (await ((AppNameViewModel)DataContext).SaveAsync()) Close();
    }
}
