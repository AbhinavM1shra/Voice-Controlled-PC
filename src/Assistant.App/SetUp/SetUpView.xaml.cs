using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using Assistant.App.Pretend;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.SetUp;

/// <summary>
/// Everything inside the set-up window: title bar, step bar, the page and the buttons. It is not the window itself (see
/// <see cref="SetUpWindow"/>), so the pictures and tests can draw it without one.
/// </summary>
public partial class SetUpView : UserControl
{
    private readonly SetUpViewModel _setUp;
    private readonly DispatcherTimer _timer = new();

    /// <param name="screen">The page to open, by its file name in design/ui-v8.</param>
    public SetUpView(string screen = "set-up/01-welcome") : this(screen, new PretendApp())
    {
    }

    /// <param name="app">What the main window shows too: a choice made here is there as well.</param>
    internal SetUpView(string screen, PretendApp app)
    {
        InitializeComponent();
        _setUp = new SetUpViewModel(app);
        DataContext = _setUp;
        // Not only a button opens a page: one moves on when its switches are on.
        _setUp.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SetUpViewModel.Current)) ShowPage(_setUp.Current!);
        };
        if (!Open(screen)) throw new ArgumentException($"\"{screen}\" is not a page of set-up.", nameof(screen));
        _timer.Tick += (_, _) => Open(_setUp.Current!.MovesOnTo!);
        // Only a page that somebody looks at moves on by itself, and not a picture.
        Loaded += (_, _) =>
        {
            Watch();
            GoToPage();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    internal SetUpViewModel SetUp => _setUp;

    internal TitleBar TitleBar => Bar;

    /// <summary>For the tests: how many times faster the two pages move on that do so by themselves.</summary>
    internal static double Hurry { get; set; } = 1;

    /// <summary>Opens a page. Returns false when it is not a page of set-up.</summary>
    internal bool Open(string screen) => _setUp.Open(screen);

    private void ShowPage(SetUpPage page)
    {
        Steps.Visibility = page.Step < 0 ? Visibility.Collapsed : Visibility.Visible;
        Back.Visibility = Show(page.BackTo);
        Other.Visibility = Show(page.Other);
        Main.Visibility = Show(page.Main);
        Watch();
        if (IsLoaded) GoToPage();

        static Visibility Show(string? words) => words is null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Pane);

    // A page that opens gets the keyboard, at its first control. It has to be drawn before. Enter is the coloured button
    // at the bottom, so a page that has only smaller buttons, or nothing at all, starts there.
    private void GoToPage()
    {
        var page = _setUp.Current!;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsLoaded || page != _setUp.Current) return;
            Keys.GoTo(Keys.First(page, control => control is not Button) ?? (Main.IsVisible ? Main : Other.IsVisible ? Other : null));
            Announce.Say(this, $"{page.Heading}. {page.Subheading}");
        });
    }

    private void Watch()
    {
        _timer.Stop();
        if (_setUp.Current?.MovesOnTo is null || !IsLoaded || Window.GetWindow(this) is null) return;
        _timer.Interval = TimeSpan.FromSeconds(_setUp.Current.MovesOnAfter / Hurry);
        _timer.Start();
    }
}
