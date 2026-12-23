using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.ViewModels;
using Assistant.Theme;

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
    private PageItem? _foundOn;

    /// <summary>With pretend data and a pretend engine: for --pretend, the pictures and the tests.</summary>
    /// <param name="screen">The page to open, by its file name in design/ui-v8.</param>
    public MainView(string screen = Home) : this(screen, new PretendApp())
    {
    }

    /// <param name="app">What it shows. After set-up that is what was chosen there.</param>
    /// <param name="voice">The engine behind it; null for the pretend one.</param>
    /// <param name="live">The real settings; null with pretend data.</param>
    internal MainView(string screen, PretendApp app, IVoice? voice = null, LiveSettings? live = null)
    {
        _shell = new ShellViewModel(app, voice ?? new PretendVoice(app), look => ((App)Application.Current).Theme.Appearance = look, live);
        InitializeComponent();
        DataContext = _shell;
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Current)) GoToPage();
        };
        Loaded += (_, _) => GoToPage();
        // The start takes a few seconds: a screen reader says when it is over, and how it went.
        var state = _shell.Voice.Now.State;
        _shell.Voice.PropertyChanged += (_, _) =>
        {
            if (state == VoiceState.Starting && _shell.Voice.Now.State != state) Announce.Say(this, $"{_shell.Voice.Title}. {_shell.Voice.Text}");
            state = _shell.Voice.Now.State;
        };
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

    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Pane);

    // A page that opens gets the keyboard, at its first control. It has to be drawn before.
    private void GoToPage()
    {
        var page = _shell.Current;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            // On a low screen the menu scrolls: the page that is open has to be in view there too.
            (Keys.First(Menu, item => item is RadioButton { DataContext: PageItem of } && of == page) as FrameworkElement)?.BringIntoView();
            // The search goes to the setting itself, and not to the top of its page.
            if (IsLoaded && page == _shell.Current && page != _foundOn) Keys.GoTo(Keys.First(page.View));
            _foundOn = null;
        });
    }

    /// <summary>Opens the page of a setting and scrolls until the setting is in view.</summary>
    internal void Open(SearchResult result)
    {
        _shell.SearchText = "";
        _foundOn = result.Page == _shell.Current ? null : result.Page;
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
        // To the setting's own control, so it can be changed right away. Some have none: then to the page.
        Keys.GoTo(Keys.First(result.Row) ?? Keys.First(result.Page.View));
        Announce.Say(this, result.Name);
    }

    private void OnHelp(object sender, RoutedEventArgs e)
    {
        if (!_shell.Voice.IsPretend) WhatToSayView.Show(this, _shell.Voice.WhatCanISay());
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
        if (Results.SelectedItem is SearchResult selected)
        {
            Results.ScrollIntoView(selected);
            // The keyboard stays in the box, so a screen reader doesn't notice this by itself.
            if (Found.IsOpen) Announce.Say(Search, selected.Name);
        }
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
