using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.App.Pretend;
using Assistant.App.ViewModels;

namespace Assistant.App;

/// <summary>
/// Everything inside the main window: title bar, menu, top bar and the open page. It is not the window itself, so the
/// pictures and tests can draw it without one.
/// </summary>
public partial class MainView : UserControl
{
    /// <summary>The page that opens first.</summary>
    internal const string Home = "settings/01-home";

    private readonly ShellViewModel _shell;

    /// <param name="screen">The page to open, by its file name in design/ui-v8.</param>
    public MainView(string screen = Home) : this(screen, new PretendApp())
    {
    }

    /// <param name="app">What it shows. After set-up that is what was chosen there.</param>
    internal MainView(string screen, PretendApp app)
    {
        _shell = new ShellViewModel(app, look => ((App)Application.Current).Theme.Appearance = look);
        InitializeComponent();
        DataContext = _shell;
        if (!_shell.Open(screen)) throw new ArgumentException($"\"{screen}\" is not a page of the main window.", nameof(screen));
    }

    internal ShellViewModel Shell => _shell;

    internal TitleBar TitleBar => Bar;

    /// <summary>Ctrl+F.</summary>
    public void GoToSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    /// <summary>Opens the page of a setting and scrolls until the setting is in view.</summary>
    internal void Open(SearchResult result)
    {
        _shell.SearchText = "";
        _shell.Open(result.Page);
        // The page has to be laid out before it knows its tabs, and where its rows are.
        UpdateLayout();
        // The row can be in a tab that is closed.
        for (DependencyObject? parent = result.Row; parent is not null; parent = LogicalTreeHelper.GetParent(parent))
            if (parent is TabItem tab) tab.IsSelected = true;
        UpdateLayout();
        // With some room above and below, so it doesn't touch the edge.
        var room = result.Row.ActualHeight / 2;
        result.Row.BringIntoView(new Rect(0, -room, result.Row.ActualWidth, result.Row.ActualHeight + 2 * room));
        // The scrolling itself waits for this; the focus would stop it halfway.
        UpdateLayout();
        // To the setting's own control, so it can be changed right away.
        result.Row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        var last = _shell.Results.Count - 1;
        switch (e.Key)
        {
            case Key.Down when Found.IsOpen:
                Results.SelectedIndex = Math.Min(Results.SelectedIndex + 1, last);
                break;
            case Key.Up when Found.IsOpen:
                Results.SelectedIndex = Math.Max(Results.SelectedIndex - 1, 0);
                break;
            case Key.Enter when Results.SelectedItem is SearchResult result:
                Open(result);
                break;
            case Key.Escape when _shell.SearchText.Length > 0:
                _shell.SearchText = "";
                break;
            default:
                return;
        }
        if (Results.SelectedItem is not null) Results.ScrollIntoView(Results.SelectedItem);
        e.Handled = true;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        // The binding may tell the view model only after this, so wait for the new results.
        Search.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Results.SelectedIndex = _shell.Results.Count > 0 ? 0 : -1;
        ShowFound();
    }

    private void OnSearchFocus(object sender, KeyboardFocusChangedEventArgs e) => ShowFound();

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SearchResult result) Open(result);
    }

    private void ShowFound() => Found.IsOpen = Search.IsKeyboardFocused && _shell.SearchText.Trim().Length > 0;
}
