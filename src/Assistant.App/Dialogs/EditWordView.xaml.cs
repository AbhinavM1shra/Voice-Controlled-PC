using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.Dialogs;

/// <summary>Edit a word: how it is written, how it sounds and what it is.</summary>
public partial class EditWordView : DialogView
{
    public EditWordView() => InitializeComponent();

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnSave(object sender, RoutedEventArgs e)
    {
        ((EditWordViewModel)DataContext).Save();
        Close();
    }
}
