using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.Dialogs;

/// <summary>Change the talk key. It is not in the design, so it uses the parts of the set-up page about answering Windows.</summary>
public partial class TalkKeyView : DialogView
{
    public TalkKeyView() => InitializeComponent();

    internal static Size Size => new(560, 524);

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnSave(object sender, RoutedEventArgs e)
    {
        ((TalkKeyViewModel)DataContext).Save();
        Close();
    }
}
