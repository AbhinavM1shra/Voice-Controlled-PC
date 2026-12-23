using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.Dialogs;

/// <summary>Another name or profile ID. It is not in the design.</summary>
public partial class ProfileView : DialogView
{
    public ProfileView() => InitializeComponent();

    internal static Size Size => new(480, 420);

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (((RenameViewModel)DataContext).Save()) Close();
    }
}
