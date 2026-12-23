using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.Dialogs;

/// <summary>Bring in a list: says what will be added, and asks. It is not in the design.</summary>
public partial class ImportView : DialogView
{
    public ImportView() => InitializeComponent();

    internal static Size Size => new(560, 640);

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        ((ImportViewModel)DataContext).IsWanted = true;
        Close();
    }
}
