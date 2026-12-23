using System.Windows;
using System.Windows.Input;
using Assistant.App.Dialogs;
using Assistant.App.ViewModels;

namespace Assistant.App.Pages;

/// <summary>Your words: names and words it should know, apps, fixes and phrases.</summary>
public partial class YourWordsPage : SettingsPage
{
    public YourWordsPage() => InitializeComponent();

    // Enter in one of the two boxes is the button "Add".
    private void OnNewWordKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((YourWordsViewModel)DataContext).Add.Execute(null);
        e.Handled = true;
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        var word = (Word)((FrameworkElement)sender).DataContext;
        DialogWindow.Show(this, "settings/15-edit-a-word", new EditWordView { DataContext = new EditWordViewModel(word) });
    }
}
