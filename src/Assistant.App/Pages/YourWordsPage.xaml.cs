using System.Windows;
using Assistant.App.Dialogs;
using Assistant.App.ViewModels;

namespace Assistant.App.Pages;

/// <summary>Your words: names and words it should know, apps, fixes and phrases.</summary>
public partial class YourWordsPage : SettingsPage
{
    public YourWordsPage() => InitializeComponent();

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        var word = (Word)((FrameworkElement)sender).DataContext;
        DialogWindow.Show(this, "settings/15-edit-a-word", new EditWordView { DataContext = new EditWordViewModel(word) });
    }
}
