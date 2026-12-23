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
        var word = ((YourWordsViewModel)DataContext).EditorOf((WordRow)((FrameworkElement)sender).DataContext);
        // Without what is only drawn it is a smaller window than in the design.
        DialogWindow.Show(this, "settings/15-edit-a-word", new EditWordView { DataContext = word }, word.IsPretend ? null : new Size(560, 420));
    }
}
