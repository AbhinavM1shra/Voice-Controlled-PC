using System.Windows;

namespace Assistant.App.Dialogs;

/// <summary>Asks before something that can't be undone. Enter and Esc are "Cancel".</summary>
public partial class AskView : DialogView
{
    private bool _yes;

    private AskView(string question, string words, string yes)
    {
        InitializeComponent();
        WindowTitle = AppInfo.Name;
        (Question.Text, Words.Text, Yes.Content) = (question, words, yes);
    }

    /// <summary>Opens it on top of the window that <paramref name="from"/> is in, and waits for the answer.</summary>
    /// <param name="yes">The words on the button that does it.</param>
    internal static bool Ask(DependencyObject from, string question, string words, string yes)
    {
        var view = new AskView(question, words, yes);
        DialogWindow.Show(from, "ask", view, new Size(480, 280));
        return view._yes;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnYes(object sender, RoutedEventArgs e)
    {
        _yes = true;
        Close();
    }
}
