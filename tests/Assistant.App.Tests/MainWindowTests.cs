using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Assistant.App.Pages;
using Assistant.App.Pretend;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>Step 3: the main window with its title bar, menu, top bar, search and pages.</summary>
public class MainWindowTests
{
    public static TheoryData<string> PageScreens => [.. new ShellViewModel(new PretendApp()).Pages.Select(p => p.Screen)];

    [Theory]
    [MemberData(nameof(PageScreens))]
    public void The_window_around_each_page_is_like_the_design(string name) => Wpf.Run(() =>
    {
        try
        {
            foreach (var (appearance, set) in ((Appearance, ColorSet)[])[(Appearance.Light, ColorSet.Light), (Appearance.Dark, ColorSet.Dark)])
            {
                Wpf.App.Theme.Appearance = appearance;
                using var errors = new WpfErrors();
                using var stage = new Stage(ScreenList.Find(name)!.Draw!(), 1280, 800);
                var colors = ThemeManager.Load(set);

                // The files of the other pages say "the same as in 01-home, with this page selected" for everything around the
                // page. The profile's picture shows what that means for its name: bold, in the selected colour.
                var around = LayoutFile.Read("settings/01-home").TakeWhile(i => i.Name != "Page")
                    .Select(i => name == "settings/11-your-profile" && i is { IsText: true, Name: "Priya" } ? i with { Rest = "Text.Label, Primary.OnTonal" } : i).ToList();
                var title = LayoutFile.Read(name).Where(i => i.IsText && i.Notes[0] == "Text.Page").ToList();
                Assert.Equal(name == "settings/01-home" ? 0 : 1, title.Count);
                Assert.Empty(Look.Differences(stage.View, [.. around, .. title], _ => colors));

                foreach (var button in (string[])["Minimise", "Maximise", "Close", "Hide menu", "Help with commands", "Pause"])
                {
                    var ours = Look.Bounds(Look.All<Button>(stage.View).Single(b => AutomationProperties.GetName(b) == button), stage.View);
                    var design = around.Single(i => i.Name == button && !i.IsText).Bounds;
                    Assert.True((ours.TopLeft - design.TopLeft).Length <= 4 && ours.Size == design.Size, $"{button} is at {ours}, the design has {design}");
                }
                var search = Look.Bounds(Look.All<TextBox>(stage.View).Single(), stage.View);
                Assert.Equal(new Rect(576, 40, 340, 32), search);

                var selected = Assert.Single(Look.All<RadioButton>(stage.View), b => b.IsChecked == true);
                Assert.Equal(name, ((PageItem)selected.DataContext).Screen);
                errors.AssertNone();
            }
        }
        finally
        {
            Wpf.App.Theme.Appearance = Appearance.Light;
        }
    });

    /// <summary>In this step the pages have their cards and rows, without the controls on the right. Their words must be the design's.</summary>
    [Theory]
    [MemberData(nameof(PageScreens))]
    public void Every_card_and_row_has_the_words_of_the_design(string name) => Wpf.Run(() =>
    {
        using var stage = new Stage(new MainView(name), 1280, 800);
        var page = Look.All<SettingsPage>(stage.View).Single();
        var design = LayoutFile.Read(name).Where(i => i.IsText).Select(i => (i.Name, Style: i.Notes[0])).ToHashSet();
        var cards = Look.All<Card>(page).ToList();
        var rows = Look.All<SettingsRow>(page).ToList();
        Assert.NotEmpty(cards);
        Assert.NotEmpty(rows);
        Assert.All(cards, c => Assert.Contains((c.Title!, "Text.Title"), design));
        Assert.All(rows, r => Assert.Contains((r.Title, "Text.Label"), design));
        Assert.All(rows.Where(r => r.Help.Length > 0), r => Assert.Contains((r.Help, "Text.Helper"), design));
    });

    [Fact]
    public void The_menu_opens_what_the_design_says() => Wpf.Run(() =>
    {
        using var stage = new Stage(new MainView(), 1280, 800);
        var shell = ((MainView)stage.View).Shell;
        var items = LayoutFile.Read("settings/01-home").Where(i => i.Name.StartsWith("Menu item / ", StringComparison.Ordinal) || i.Name == "Your profile").ToList();
        Assert.Equal(11, items.Count);
        var buttons = Look.All<RadioButton>(stage.View).ToList();
        foreach (var item in items.Skip(1))
        {
            // The way a screen reader and our own voice commands choose it.
            var name = item.Name == "Your profile" ? "Priya" : item.Name["Menu item / ".Length..];
            var peer = buttons.Select(b => UIElementAutomationPeer.CreatePeerForElement(b)).Single(p => p.GetName() == name);
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
            Assert.Equal(item.Opens, shell.Current.Screen);
            Assert.Single(buttons, b => b.IsChecked == true);
            stage.View.UpdateLayout();
            Assert.Same(shell.Current.View, Look.All<SettingsPage>(stage.View).Single());
        }
    });

    [Fact]
    public void A_page_is_kept_when_another_one_opens() => Wpf.Run(() =>
    {
        var shell = new ShellViewModel(new PretendApp());
        var general = shell.Pages.Single(p => p.Name == "General");
        shell.Open(general);
        var view = shell.Current.View;
        shell.Open(shell.Pages[0]);
        shell.Open(general);
        Assert.Same(view, shell.Current.View);
    });

    [Fact]
    public void Hide_menu_leaves_the_icons_with_tips() => Wpf.Run(() =>
    {
        using var stage = new Stage(new MainView(), 1280, 800);
        var button = Look.All<Button>(stage.View).Single(b => AutomationProperties.GetName(b) == "Hide menu");
        var items = Look.All<RadioButton>(stage.View).ToList();
        var icons = items.Select(i => Look.Bounds(Look.All<Icon>(i).FirstOrDefault() ?? (FrameworkElement)i, stage.View).TopLeft).SkipLast(1).ToList();
        Assert.All(items, i => Assert.False(ToolTipService.GetIsEnabled(i)));

        button.Command.Execute(null);
        stage.View.UpdateLayout();
        Assert.Equal("Show menu", AutomationProperties.GetName(button));
        Assert.Equal(68, button.TranslatePoint(new Point(-16, 0), stage.View).X);
        Assert.Equal(icons, items.Select(i => Look.Bounds(Look.All<Icon>(i).FirstOrDefault() ?? (FrameworkElement)i, stage.View).TopLeft).SkipLast(1));
        Assert.All(items, i => Assert.True(ToolTipService.GetIsEnabled(i)));
        Assert.All(items, i => Assert.Equal(((PageItem)i.DataContext).Name, i.ToolTip));
        Assert.DoesNotContain(Look.All<TextBlock>(stage.View), t => t.Text is "Activity" or "Set it up" or "Keep it safe" or "Version 1.2");
        // The large mark still has all its room.
        Assert.Equal([18, 32], Look.All<AppMark>(stage.View).Select(m => m.DesiredSize.Width).Order());

        button.Command.Execute(null);
        stage.View.UpdateLayout();
        Assert.Equal(248, button.TranslatePoint(new Point(-16, 0), stage.View).X);
    });

    [Theory]
    [InlineData(1280, false, 2)]
    [InlineData(1000, false, 2)]
    [InlineData(999, false, 1)]
    [InlineData(960, false, 1)]
    [InlineData(960, true, 2)]
    public void A_narrow_window_has_one_column(double width, bool menuHidden, int columns) => Wpf.Run(() =>
    {
        var view = new MainView("settings/04-general");
        view.Shell.IsMenuHidden = menuHidden;
        using var stage = new Stage(view, width, 640);
        var cards = Look.All<Card>(stage.View).Select(c => Look.Bounds(c, stage.View)).ToList();
        Assert.Equal(columns, cards.Select(c => c.Left).Distinct().Count());
        // Nothing is cut off at the side, and what doesn't fit below can be scrolled to.
        Assert.All(cards, c => Assert.True(c.Right <= width - 32 + 0.5));
        if (columns == 1) Assert.True(Look.All<ScrollViewer>(stage.View).First(s => s.Name == "Scroller").ScrollableHeight > 0);
    });

    [Theory]
    [InlineData("microphone", "Microphone|General")]
    [InlineData("TALK KEY", "Talk key|General")]
    [InlineData("hands free", "Hands-free|General")]
    [InlineData("where the status", "Bar position|General")]
    [InlineData("you're hands", "Ignore other people’s voices|General")]
    [InlineData("say click this", "Point and say “click this”|Features")]
    [InlineData("pin", "Use Windows PIN, face or fingerprint|Your profile")]
    [InlineData("4.9", "Where they’re kept|Features")]
    [InlineData("remove voice", "Remove Voice control|Updates")]
    public void Search_finds_a_setting_by_its_title_and_small_text(string text, string expected) => Wpf.Run(() =>
    {
        using var stage = new Stage(new MainView(), 1280, 800);
        var shell = ((MainView)stage.View).Shell;
        shell.SearchText = text;
        Stage.Wait();
        // The first search makes the pages; their small texts from the view models are there a moment later.
        shell.SearchText = "";
        shell.SearchText = text;
        Assert.NotEmpty(shell.Results);
        Assert.Equal(expected, $"{shell.Results[0].Title}|{shell.Results[0].PageTitle}");
        Assert.InRange(shell.Results.Count, 1, SettingsSearch.Most);
    });

    [Fact]
    public void Search_without_a_result_says_so() => Wpf.Run(() =>
    {
        var shell = new ShellViewModel(new PretendApp()) { SearchText = "zzz" };
        Assert.True(shell.HasNoResults);
        shell.SearchText = "   ";
        Assert.Empty(shell.Results);
    });

    [Fact]
    public void A_result_opens_its_page_with_the_row_in_view() => Wpf.Run(() =>
    {
        // The smallest window, where the last rows of a page are far below its edge.
        using var stage = new Stage(new MainView(), 960, 640);
        var view = (MainView)stage.View;
        view.Shell.SearchText = "remove voice";
        view.Open(view.Shell.Results[0]);
        Stage.Wait();
        view.UpdateLayout();
        Assert.Equal("settings/10-updates", view.Shell.Current.Screen);
        Assert.Equal("", view.Shell.SearchText);
        var row = Look.All<SettingsRow>(view).Single(r => r.Title == "Remove Voice control");
        var scroller = Look.All<ScrollViewer>(view).First(s => s.Name == "Scroller");
        Assert.True(scroller.VerticalOffset > 0);
        var at = Look.Bounds(row, view);
        Assert.True(at.Top >= 80 && at.Bottom <= 640, $"the row is at {at}");
    });

    [Fact]
    public void The_window_starts_as_large_as_the_design_or_the_screen() => Wpf.Run(() => InWindow((window, view) =>
    {
        var room = SystemParameters.WorkArea;
        Assert.Equal((Math.Min(1280, room.Width), Math.Min(800, room.Height)), (window.Width, window.Height));
        Assert.Equal((960, 640), (window.MinWidth, window.MinHeight));
        Assert.Equal(ResizeMode.CanResize, window.ResizeMode);
        Assert.Equal(AppInfo.Name, window.Title);
        var find = Assert.Single(window.InputBindings.OfType<KeyBinding>());
        Assert.Equal((Key.F, ModifierKeys.Control), (find.Key, find.Modifiers));
        find.Command.Execute(null);
        Assert.Equal("Search", Assert.IsType<TextBox>(FocusManager.GetFocusedElement(window)).Name);
    }));

    /// <summary>What Windows asks to know where the title bar, the edges and the maximise button are.</summary>
    [Fact]
    public void Windows_can_drag_size_and_snap_the_window() => Wpf.Run(() => InWindow((window, view) =>
    {
        const int client = 1, caption = 2, maximise = 9, left = 10, top = 12, bottomRight = 17;
        Assert.Equal(caption, At(600, 16));
        Assert.Equal(maximise, At(window.ActualWidth - 46 - 23, 16));
        Assert.Equal(client, At(window.ActualWidth - 23, 16));
        Assert.Equal(client, At(window.ActualWidth - 2 * 46 - 23, 16));
        Assert.Equal(client, At(600, 56));
        Assert.Equal(left, At(1, 300));
        Assert.Equal(top, At(600, 1));
        Assert.Equal(bottomRight, At(window.ActualWidth - 1, window.ActualHeight - 1));

        int At(double x, double y)
        {
            var point = view.PointToScreen(new Point(x, y));
            return (int)SendMessage(new WindowInteropHelper(window).Handle, 0x84, 0, (nint)(((int)point.Y << 16) | ((int)point.X & 0xFFFF)));
        }
    }));

    [Fact]
    public void The_maximise_button_shows_the_pointer_and_says_what_it_does() => Wpf.Run(() => InWindow((window, view) =>
    {
        var button = view.TitleBar.MaximiseButton;
        var handle = new WindowInteropHelper(window).Handle;
        SendMessage(handle, 0xA0, 9, 0);
        Assert.True(Ui.GetIsHot(button));
        Assert.Equal(0.08, ((UIElement)button.Template.FindName("Over", button)).Opacity);
        SendMessage(handle, 0x2A2, 0, 0);
        Assert.False(Ui.GetIsHot(button));

        view.TitleBar.ShowState(WindowState.Maximized);
        Assert.Equal("Restore", AutomationProperties.GetName(button));
        view.TitleBar.ShowState(WindowState.Normal);
        Assert.Equal("Maximise", AutomationProperties.GetName(button));
    }));

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    public void A_maximised_window_is_moved_in_by_what_windows_puts_outside(double dpi)
    {
        var outside = WindowFrame.OutsideScreen(dpi);
        Assert.InRange(outside.Left, 4, 12);
        Assert.Equal(outside.Left, outside.Right);
        Assert.Equal(outside.Top, outside.Bottom);
    }

    [Fact]
    public void Buttons_with_nothing_behind_them_say_so() => Wpf.Run(() => InWindow((window, view) =>
    {
        foreach (var name in (string[])["Help with commands", "Pause"])
        {
            var button = Look.All<Button>(view).Single(b => AutomationProperties.GetName(b) == name);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal("Not working yet", NotYet.Current!.Content);
            Assert.Same(button, NotYet.Current.PlacementTarget);
            NotYet.Current.IsOpen = false;
        }
    }));

    /// <summary>Rules 3 and 5 of the brief: sizes, colours and fonts come from the theme, and made-up values from Pretend.</summary>
    [Fact]
    public void Pages_have_no_sizes_colours_or_fonts_of_their_own()
    {
        var pages = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", "Assistant.App", "Pages"), "*Page.xaml").Where(f => Path.GetFileName(f) != "SettingsPage.xaml").ToList();
        Assert.Equal(11, pages.Count);
        foreach (var page in pages)
        {
            var xaml = File.ReadAllText(page);
            Assert.DoesNotMatch("""\b(Width|Height|Margin|Padding|FontSize|FontFamily|FontWeight|Gap|SideWidth)="[^{]""", xaml);
            Assert.DoesNotMatch("""(Background|Foreground|Fill|BorderBrush)="[^{]""", xaml);
            Assert.DoesNotMatch("Priya|priya|661|4\\.9|4\\.2 GB", xaml);
        }
    }

    [Fact]
    public void The_app_name_is_in_one_place()
    {
        var files = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", "Assistant.App"), "*.*", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(f, @"\.(cs|xaml)$") && !f.Contains(@"\obj\") && !f.Contains(@"\bin\"));
        Assert.Equal(["AppInfo.cs"], files.Where(f => File.ReadAllText(f).Contains("Voice control", StringComparison.Ordinal)).Select(Path.GetFileName));
    }

    /// <summary>A real window, but outside the screen and without taking the keyboard from whoever uses this PC.</summary>
    private static void InWindow(Action<MainWindow, MainView> check)
    {
        var view = new MainView();
        var window = new MainWindow(view) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            Stage.Wait();
            check(window, view);
        }
        finally
        {
            window.Close();
        }
    }

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
}
