using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Pretend;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Step 5: the set-up window. SettingsTests compares its pages with the design and clicks their buttons.</summary>
public class SetUpTests
{
    [Fact]
    public void The_whole_way_from_welcome_to_home() => Wpf.Run(() =>
    {
        var window = new SetUpWindow(new SetUpView());
        var closed = false;
        window.Closed += (_, _) => closed = true;
        OffScreen(window, () =>
        {
            var view = window.View;
            var steps = Look.All<StepBar>(view).ToList();
            Assert.Empty(steps);
            var seen = new List<string>();
            var home = new List<Window>();
            var show = Windows.Show;
            try
            {
                SetUpView.Hurry = 50;
                Windows.Show = home.Add;
                view.SetUp.App.KeepRecordings.IsOn = true;
                while (view.SetUp.CurrentScreen != "set-up/25-face-and-hands" && seen.Count < 40)
                {
                    seen.Add(view.SetUp.CurrentScreen["set-up/".Length..][..2]);
                    // The step bar is one and the same all the time, and only the page changes.
                    if (seen.Count == 2) steps = [Look.All<StepBar>(view).Single()];
                    if (seen.Count > 2) Assert.Same(steps[0], Look.All<StepBar>(view).Single());
                    if (view.SetUp.Current!.MovesOnTo is { } next) Until(() => view.SetUp.CurrentScreen == next);
                    else Click(Look.All<Button>(view).Single(b => b.IsDefault));
                    view.UpdateLayout();
                }
            }
            finally
            {
                (SetUpView.Hurry, Windows.Show) = (1, show);
            }
            Assert.Equal("01 02 04 05 07 08 09 10 11 12 13 14 15 16 17 18 19 20 21 22 23 24", string.Join(' ', seen));
            // "Set it up" on this page is for a later stage. "Not now" goes on.
            Click(Called(view, "Not now"));
            Assert.Equal("set-up/26-ready", view.SetUp.CurrentScreen);
            view.UpdateLayout();
            try
            {
                Windows.Show = home.Add;
                Click(Called(view, "Open home"));
            }
            finally
            {
                Windows.Show = show;
            }
            Assert.True(closed);
            // What was chosen in set-up is in the main window.
            var main = Assert.IsType<MainWindow>(Assert.Single(home));
            Assert.Equal(MainView.Home, main.View.Shell.Current.Screen);
            Assert.True(main.View.Shell.App.KeepRecordings.IsOn);
        });
    });

    [Fact]
    public void Open_home_goes_back_to_the_main_window_that_is_there() => Wpf.Run(() =>
    {
        var main = new MainWindow(new MainView("settings/04-general"));
        OffScreen(main, () =>
        {
            var show = Windows.ShowOnTop;
            SetUpWindow? setUp = null;
            try
            {
                Windows.ShowOnTop = window => setUp = Assert.IsType<SetUpWindow>(window);
                Click(Called(main.View, "Test"));
            }
            finally
            {
                Windows.ShowOnTop = show;
            }
            Assert.Equal("set-up/13-test-your-microphone", setUp!.View.SetUp.CurrentScreen);
            Assert.Same(main, setUp.Owner);
            Assert.Same(main.View.Shell.App, setUp.View.SetUp.App);
            var closed = false;
            setUp.Closed += (_, _) => closed = true;
            setUp.GoHome();
            Assert.True(closed);
            Assert.Equal(MainView.Home, main.View.Shell.Current.Screen);
        });
    });

    [Fact]
    public void A_page_that_moves_on_stops_when_somebody_leaves_it() => Wpf.Run(() =>
    {
        var window = new SetUpWindow(new SetUpView("set-up/18-practise-a-command-waiting"));
        OffScreen(window, () =>
        {
            Click(Called(window.View, "Skip"));
            Assert.Equal("set-up/21-practise-numbers", window.View.SetUp.CurrentScreen);
            try
            {
                SetUpView.Hurry = 50;
                Pump(200);
                Assert.Equal("set-up/21-practise-numbers", window.View.SetUp.CurrentScreen);
                window.View.Open("set-up/18-practise-a-command-waiting");
                Until(() => window.View.SetUp.CurrentScreen == "set-up/19-practise-a-command-not-heard");
            }
            finally
            {
                SetUpView.Hurry = 1;
            }
        });
    });

    [Fact]
    public void The_two_pages_wait_as_long_as_the_design_says() => Wpf.Run(() =>
    {
        foreach (var name in (string[])["set-up/04-checking-your-pc", "set-up/18-practise-a-command-waiting"])
        {
            var line = File.ReadLines(Path.Combine(LayoutFile.Folder, name + ".layout.txt")).Single(l => l.Contains("MOVES ON BY ITSELF", StringComparison.Ordinal));
            var page = new SetUpView(name).SetUp.Current!;
            Assert.EndsWith(FormattableString.Invariant($"MOVES ON BY ITSELF after {page.MovesOnAfter} s to {page.MovesOnTo}"), line, StringComparison.Ordinal);
        }
        Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(LayoutFile.Folder, "set-up"), "*.txt").Count(f => File.ReadAllText(f).Contains("MOVES ON BY ITSELF", StringComparison.Ordinal)));
    });

    [Fact]
    public void The_window_keeps_its_size() => Wpf.Run(() =>
    {
        var window = new SetUpWindow(new SetUpView());
        OffScreen(window, () =>
        {
            Assert.Equal((960, Math.Min(760, SystemParameters.WorkArea.Height), ResizeMode.CanMinimize, "Set up Voice control"), (window.Width, window.Height, window.ResizeMode, window.Title));
            Assert.Equal(["Minimise", "Close"], Look.All<Button>(window.View.TitleBar).Select(AutomationProperties.GetName));
            const int inside = 1, titleBar = 2;
            Assert.Equal(titleBar, HitTest(window, window.View, 400, 16));
            Assert.Equal(inside, HitTest(window, window.View, 960 - 69, 16));
            Assert.Equal(inside, HitTest(window, window.View, 1, 300));
        });
    });

    /// <summary>Rule 4: what is typed as a password is in the box and nowhere else, and it is gone with the page.</summary>
    [Theory]
    [InlineData("set-up/02-sign-in", "Sign in")]
    [InlineData("set-up/03-create-your-profile", "Create")]
    [InlineData("set-up-problems/01-wrong-password", "Sign in")]
    public void No_password_is_kept(string name, string button) => Wpf.Run(() =>
    {
        var window = new SetUpWindow(new SetUpView(name));
        OffScreen(window, () =>
        {
            var view = window.View;
            var typed = new string('q', 7);
            var field = Look.All<PasswordField>(view).Single();
            Assert.Equal("Password", AutomationProperties.GetName(field));
            ((PasswordBox)field.Template.FindName("PART_Hidden", field)).Password = typed;
            Assert.True(field.HasText);

            // Any password is accepted.
            Click(Look.All<Button>(view).Single(b => b.IsDefault && Equals(b.Content, button)));
            Assert.Equal("set-up/04-checking-your-pc", view.SetUp.CurrentScreen);
            view.UpdateLayout();
            Stage.Wait();
            view.Open(name);
            view.UpdateLayout();
            Assert.False(Look.All<PasswordField>(view).Single().HasText);

            foreach (var thing in (object[])[view.SetUp, view.SetUp.App, view, view.SetUp.Current!])
                foreach (var property in thing.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0))
                    Assert.NotEqual(typed, property.GetValue(thing));
        });
    });

    [Fact]
    public void What_is_ticked_is_the_same_setting_as_in_the_main_window() => Wpf.Run(() =>
    {
        var app = new PretendApp();
        using var setUp = new Stage(new SetUpView("set-up/08-your-privacy", app), 960, 760);
        using var privacy = new Stage(new MainView("settings/09-privacy", app), 1280, 800);
        Find(setUp, "Keep recordings of my voice").IsChecked = true;
        Assert.True(Find(privacy, "Recordings of your voice").IsChecked);
        Find(privacy, "Words you correct").IsChecked = false;
        Assert.False(Find(setUp, "Learn from words I correct").IsChecked);

        static ToggleButton Find(Stage stage, string name) => Look.All<CheckBox>(stage.View).Single(c => AutomationProperties.GetName(c) == name);
    });

    [Fact]
    public void Features_change_the_download_and_talking_stays_on() => Wpf.Run(() =>
    {
        using var stage = Open("set-up/06-choose-features");
        var cards = Look.All<ToggleButton>(stage.View).Where(t => t.Style is not null && Ui.GetTitle(t).Length > 0).ToDictionary(Ui.GetTitle);
        Assert.Equal(["Talking and typing", "Longer requests", "Face and hands"], cards.Keys);
        cards["Longer requests"].IsChecked = false;
        Stage.Wait();
        Assert.Contains(Look.All<TextBlock>(stage.View), t => t.Text == "Download: 482 MB");
        cards["Longer requests"].IsChecked = true;
        Stage.Wait();
        Assert.Contains(Look.All<TextBlock>(stage.View), t => t.Text == "Download: 4.7 GB");
        cards["Talking and typing"].IsChecked = false;
        Assert.True(cards["Talking and typing"].IsChecked);
    });

    [Fact]
    public void Words_can_be_added_and_removed() => Wpf.Run(() =>
    {
        using var stage = Open("set-up/09-your-words");
        var box = Look.All<TextBox>(stage.View).Single();
        Assert.Equal(Key.Enter, Assert.IsType<KeyBinding>(Assert.Single(box.InputBindings)).Key);
        foreach (var word in (string[])["Sreelakshmi", "  ", "priya"])
        {
            box.Text = word;
            Click(Called(stage.View, "Add"));
            Assert.Equal("", box.Text);
        }
        Assert.Equal(["Priya", "Rahul", "Bengaluru", "ThinkPad", "Sreelakshmi"], Chips());
        // The fifth one does not fit next to the others.
        var chips = Look.All<RemovableChip>(stage.View).Select(c => Look.Bounds(c, stage.View)).ToList();
        Assert.Equal(chips[0].Left, chips[4].Left);
        Assert.Equal(chips[0].Bottom + 8, chips[4].Top);

        Click(Look.All<Button>(stage.View).Single(b => AutomationProperties.GetName(b) == "Remove Rahul"));
        Assert.Equal(["Priya", "Bengaluru", "ThinkPad", "Sreelakshmi"], Chips());

        string[] Chips()
        {
            Stage.Wait();
            stage.View.UpdateLayout();
            return [.. Look.All<RemovableChip>(stage.View).Select(c => (string)c.Content)];
        }
    });

    [Fact]
    public void Practice_buttons_say_what_was_clicked() => Wpf.Run(() =>
    {
        using var stage = Open("set-up/21-practise-numbers");
        Assert.Equal(["1", "2", "3"], Look.All<NumberLabel>(stage.View).Select(n => n.Content));
        Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Bold")).IsChecked = true;
        Stage.Wait();
        Assert.Contains(Look.All<TextBlock>(stage.View), t => t.Text == "Clicked Bold");
        Assert.False(Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Italic")).IsChecked);

        // The next page has the same buttons without the numbers.
        ((SetUpView)stage.View).Open("set-up/22-practise-click-this");
        Stage.Wait();
        stage.View.UpdateLayout();
        Assert.Empty(Look.All<NumberLabel>(stage.View));
        Assert.True(Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Bold")).IsChecked);
    });

    [Fact]
    public void How_to_answer_windows_is_one_of_three() => Wpf.Run(() =>
    {
        using var stage = Open("set-up/12-windows-permission-messages");
        var cards = Look.All<RadioButton>(stage.View).ToList();
        Assert.Equal([true, false, false], cards.Select(c => c.IsChecked == true));
        cards[2].IsChecked = true;
        Assert.Equal([false, false, true], cards.Select(c => c.IsChecked == true));
        Assert.Equal("Key", ((SetUpView)stage.View).SetUp.App.HowToAnswer.Selected.Name);
    });

    [Fact]
    public void Back_shows_what_was_chosen() => Wpf.Run(() =>
    {
        using var stage = Open("set-up/10-your-apps");
        Look.All<ToggleButton>(stage.View).Single(t => Ui.GetTitle(t) == "Excel").IsChecked = true;
        Click(Called(stage.View, "Next"));
        stage.View.UpdateLayout();
        Click(Called(stage.View, "Back"));
        stage.View.UpdateLayout();
        Assert.Equal("set-up/10-your-apps", Page(stage));
        Assert.True(Look.All<ToggleButton>(stage.View).Single(t => Ui.GetTitle(t) == "Excel").IsChecked);
    });

    /// <summary>Lets the program run on until something is true, but not longer than a few seconds.</summary>
    private static void Until(Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "it did not happen in 5 seconds");
            Pump(10);
        }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
}
