using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.App.Dialogs;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>
/// Step 6: the ten things that can go wrong in set-up, and the list that opens them. SettingsTests compares the pages with
/// the design and clicks their buttons.
/// </summary>
public class ProblemTests
{
    private const string Blocked = "set-up-problems/08-microphone-blocked", Test = "set-up/13-test-your-microphone";

    [Fact]
    public void The_microphone_page_moves_on_when_both_switches_are_on() => Wpf.Run(() =>
    {
        using var stage = Open(Blocked);
        var switches = Look.All<CheckBox>(stage.View).ToList();
        Assert.Equal(["Microphone access", "Let desktop apps access your microphone"], switches.Select(AutomationProperties.GetName));
        switches[0].IsChecked = true;
        Stage.Wait();
        Assert.Equal(Blocked, Page(stage));
        Assert.Single(Look.All<TextBlock>(stage.View), t => t.Text == "On");
        Assert.Single(Look.All<TextBlock>(stage.View), t => t.Text == "Off");

        switches[1].IsChecked = true;
        Assert.Equal(Test, Page(stage));
        stage.View.UpdateLayout();
        Stage.Wait();
        // The buttons are those of the new page.
        Assert.Equal(["Back", "Next"], Look.All<Button>(((SetUpView)stage.View)).Where(b => b.Content is "Back" or "Next" or "Skip" or "Open Windows settings").Select(b => b.Content));

        // Going back is possible, and changing something elsewhere does not open a page.
        ((SetUpView)stage.View).Open(Blocked);
        Assert.Equal(Blocked, Page(stage));
        ((SetUpView)stage.View).Open("set-up/11-permissions");
        ((SetUpView)stage.View).SetUp.App.WindowsMicrophone.IsOn = false;
        ((SetUpView)stage.View).SetUp.App.WindowsMicrophone.IsOn = true;
        Assert.Equal("set-up/11-permissions", Page(stage));
    });

    [Fact]
    public void Forgot_password_opens_its_page() => Wpf.Run(() =>
    {
        using var stage = Open("set-up/02-sign-in");
        Click(Called(stage.View, "Forgot password?"));
        stage.View.UpdateLayout();
        Assert.Equal("set-up-problems/02-forgot-your-password", Page(stage));
        Click(Called(stage.View, "Carry on"));
        Assert.Equal("set-up/02-sign-in", Page(stage));
    });

#if DEBUG
    [Fact]
    public void Ctrl_Shift_D_opens_a_problem_from_the_main_window() => Wpf.Run(() =>
    {
        var main = new MainWindow(new MainView());
        OffScreen(main, () =>
        {
            var opened = OpenFromList(main, 5, out var names);
            Assert.Equal(
                ["1 Wrong password", "2 Forgot your password", "3 Not on this PC", "4 Not enough space", "5 No internet", "6 Download problem", "7 Too slow on this PC", "8 Microphone blocked", "9 Camera covered", "10 Blocked by your company"],
                names);
            var setUp = Assert.IsType<SetUpWindow>(Assert.Single(opened));
            Assert.Equal("set-up-problems/05-no-internet", setUp.View.SetUp.CurrentScreen);
            Assert.Same(main, setUp.Owner);
            setUp.Close();
        });
    });

    [Fact]
    public void Ctrl_Shift_D_in_set_up_stays_in_the_same_window() => Wpf.Run(() =>
    {
        var setUp = new SetUpWindow(new SetUpView());
        OffScreen(setUp, () =>
        {
            Assert.Empty(OpenFromList(setUp, 10, out _));
            Assert.Equal("set-up-problems/10-blocked-by-your-company", setUp.View.SetUp.CurrentScreen);
            // Closing the list without choosing changes nothing.
            Assert.Empty(OpenFromList(setUp, null, out _));
            Assert.Equal("set-up-problems/10-blocked-by-your-company", setUp.View.SetUp.CurrentScreen);
        });
    });

    /// <summary>Presses Ctrl+Shift+D, and then the button with this number in the list. Returns the windows that open after it.</summary>
    private static List<Window> OpenFromList(Window window, int? number, out List<object> names)
    {
        var show = Windows.ShowOnTop;
        var opened = new List<Window>();
        var seen = new List<object>();
        try
        {
            Windows.ShowOnTop = first =>
            {
                Windows.ShowOnTop = opened.Add;
                var view = Assert.IsType<DialogView>(Assert.IsType<DialogWindow>(first).Content);
                Assert.Same(window, first.Owner);
                view.Measure(new Size(first.Width, first.Height));
                view.Arrange(new Rect(0, 0, first.Width, first.Height));
                view.UpdateLayout();
                var buttons = Look.All<Button>(view).Where(b => b.Content is string).ToList();
                // They all fit, so nobody has to scroll.
                Assert.True(Look.Bounds(buttons[^1], view).Bottom < first.Height);
                seen.AddRange(buttons.Select(b => b.Content));
                if (number is { } n) Click(buttons[n - 1]);
                else first.Close();
            };
            // Without Shift, or with another letter, nothing happens.
            Press(window, Key.D, ModifierKeys.Control);
            Press(window, Key.S, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.Empty(seen);
            Press(window, Key.D, ModifierKeys.Control | ModifierKeys.Shift);
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
        names = seen;
        return opened;
    }
#else
    [Fact]
    public void A_release_build_has_no_list() => Wpf.Run(() =>
    {
        Assert.DoesNotContain(typeof(App).Assembly.GetTypes(), t => t.Name.Contains("ProblemList", StringComparison.Ordinal));
        foreach (var window in (Window[])[new MainWindow(new MainView()), new SetUpWindow(new SetUpView())])
            OffScreen(window, () =>
            {
                var opened = new List<string>();
                using var catching = new Catch(opened, []);
                Press(window, Key.D, ModifierKeys.Control | ModifierKeys.Shift);
                Assert.Empty(opened);
            });
    });
#endif
}
