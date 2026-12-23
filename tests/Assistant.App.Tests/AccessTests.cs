using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Assistant.App.Dialogs;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Step 7: every screen works with only a keyboard, a screen reader or voice commands.</summary>
public class AccessTests
{
    public static TheoryData<string> Screens => SettingsTests.Screens;

    // What a screen reader hears

    /// <summary>Every text, the headings, the names of the buttons, and nothing from the code.</summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public void A_screen_reader_gets_what_is_on_the_screen(string name) => Wpf.Run(() =>
    {
        using var stage = Open(name);
        var heard = Heard(stage.View).ToList();
        var all = string.Join('\n', heard.SelectMany(p => (string[])[p.GetName(), p.GetHelpText()]));
        // The step bar is one sentence, such as "Step 3 of 5, Allow and test". A drop-down gives its words as its value.
        var elsewhere = Look.All<StepBar>(stage.View).SelectMany(Look.All<TextBlock>).Concat(Look.All<ComboBox>(stage.View).SelectMany(Look.All<TextBlock>)).ToHashSet();
        var missing = Look.All<TextBlock>(stage.View).Except(elsewhere).Select(t => t.Text).Where(t => t.Length > 1 && !all.Contains(t, StringComparison.Ordinal)).ToList();
        Assert.Equal([], missing);
        Assert.DoesNotContain("Assistant.", all, StringComparison.Ordinal);
        Assert.DoesNotContain("{", all, StringComparison.Ordinal);
        Assert.DoesNotContain(heard, p => p.GetAutomationControlType() == AutomationControlType.DataItem);

        var headings = heard.Where(p => p.GetHeadingLevel() != AutomationHeadingLevel.None).ToLookup(p => p.GetHeadingLevel(), p => p.GetName());
        var titles = LayoutFile.Read(name).Where(i => i.IsText && i.Notes[0] is "Text.Page" or "Text.Greeting" && !i.Notes.Contains("Primary.OnTonal")).Select(i => i.Name);
        Assert.Equal(titles, headings[AutomationHeadingLevel.Level1]);
        // The titles of cards. Other large words, such as the text of an email, are not titles.
        Assert.Equal([], Look.All<Card>(stage.View).Select(c => c.Title).OfType<string>().Except(headings[AutomationHeadingLevel.Level2]));

        foreach (var button in Look.All<ButtonBase>(stage.View).Where(b => b.Focusable))
        {
            var words = button.Content as string ?? (Ui.GetTitle(button) is { Length: > 0 } title ? title : null);
            if (words is not null) Assert.Equal(words, NameOf(button));
            else Assert.False(string.IsNullOrWhiteSpace(NameOf(button)), $"{button} has no name");
        }
    });

    [Fact]
    public void Rows_and_pages_say_what_they_belong_to() => Wpf.Run(() =>
    {
        InWindow(WindowFor("settings/04-general"), () =>
        {
            var view = Application.Current.Windows.OfType<MainWindow>().Last().View;
            Assert.Equal("Talk key", UIElementAutomationPeer.CreatePeerForElement(Called(view, "Change")).GetHelpText());
            var groups = Heard(view).Where(p => p.GetAutomationControlType() is AutomationControlType.Group or AutomationControlType.Pane).Select(p => p.GetName());
            Assert.Equal(["Menu", "Pages", "General", "Talking", "App", "Bar position", "Appearance"], groups);
        });
        InWindow(WindowFor("set-up/11-permissions"), () =>
        {
            var window = Application.Current.Windows.OfType<SetUpWindow>().Last();
            Assert.Contains("Step 3 of 5, Allow and test", Heard(window).Select(p => p.GetName()));
        });
    });

    [Fact]
    public void Things_that_only_appear_are_said() => Wpf.Run(() =>
    {
        var (say, open, said) = (Announce.Say, NotYet.Open, new List<string>());
        try
        {
            (Announce.Say, NotYet.Open) = ((_, words) => said.Add(words), _ => { });
            var setUp = new SetUpWindow(new SetUpView("set-up/16-hands-free"));
            InWindow(setUp, () => Click(Called(setUp.View, "Next")));
            Assert.Equal("Tap it twice to go hands-free. It keeps listening until you tap twice again.", said[0]);

            said.Clear();
            var main = new MainWindow(new MainView());
            InWindow(main, () =>
            {
                Click(Look.All<Button>(main).Single(b => AutomationProperties.GetName(b) == "Help with commands"));
                Press(Key.F, ModifierKeys.Control);
                Type("camera");
                Press(Key.Down);
            });
            Assert.Equal(["Not working yet", "Camera, Permissions"], said);
        }
        finally
        {
            (Announce.Say, NotYet.Open) = (say, open);
        }
    });

    // The keyboard

    /// <summary>
    /// Tab goes through each page in the order of the layout file, which is the reading order, and reaches everything. The
    /// pages of a window are opened one after another in the same window, as a user does.
    /// </summary>
    [Theory]
    [InlineData("settings/", 14)]
    [InlineData("set-up/", 26)]
    [InlineData("set-up-problems/", 10)]
    [InlineData("settings/15-edit-a-word", 1)]
    [InlineData("settings/16-change-gestures", 1)]
    [InlineData("settings/17-about", 1)]
    public void Tab_follows_the_reading_order_and_reaches_everything(string start, int count) => Wpf.Run(() =>
    {
        var names = ScreenList.All.Select(s => s.Name).Where(n => n.StartsWith(start, StringComparison.Ordinal)).ToList();
        if (start == "settings/") names.RemoveAll(n => n is "settings/15-edit-a-word" or "settings/16-change-gestures" or "settings/17-about");
        Assert.Equal(count, names.Count);
        var window = WindowFor(names[0]);
        InWindow(window, () =>
        {
            var wrong = new List<string>();
            foreach (var name in names)
            {
                if (window.Content is MainView main) main.Shell.Open(name);
                if (window.Content is SetUpView setUp) setUp.Open(name);
                Stage.Wait();
                Walk(name, window, wrong);
            }
            Assert.Equal([], wrong);
        });

        static void Walk(string name, Window window, List<string> wrong)
        {
            var stops = Look.All<Control>(window).Where(c => c is { Focusable: true, IsTabStop: true, IsEnabled: true } and not (ScrollViewer or Window or TabItem { IsSelected: false })).ToList();
            if (Keyboard.FocusedElement == window || Keyboard.FocusedElement is null) Press(Key.Tab);
            var visited = new List<Control>();
            for (var i = 0; i < stops.Count + 5 && Keyboard.FocusedElement is Control now && !visited.Contains(now); i++)
            {
                visited.Add(now);
                Press(Key.Tab);
            }
            wrong.AddRange(stops.Except(visited).Select(c => $"{name}: Tab does not reach {NameOf(c)}"));

            // Round it goes, so start counting at the first control of the page.
            var view = (FrameworkElement)window.Content;
            var order = new List<Control>();
            foreach (var item in Inside(name).Where(i => i.Control is "Button" or "Toggle" or "Tick box" || i.Name is "Field" or "Slider" || (i.Name == "Menu" && i.Bounds.Height == 40)))
                if (visited.Where(v => !order.Contains(v) && Near(Look.Bounds(v, view), item.Bounds)).MinBy(v => (Look.Bounds(v, view).TopLeft - item.Bounds.TopLeft).Length) is { } control) order.Add(control);
            if (order.Count == 0) return;
            var first = visited.IndexOf(order[0]);
            var round = visited.Skip(first).Concat(visited.Take(first)).Where(order.Contains).ToList();
            if (!order.SequenceEqual(round)) wrong.Add($"{name}: Tab goes {string.Join(" > ", round.Select(NameOf))}, the design has {string.Join(" > ", order.Select(NameOf))}");
        }

        static bool Near(Rect ours, Rect design) => Math.Abs(ours.Top + ours.Height / 2 - design.Top - design.Height / 2) <= 4 && (Math.Abs(ours.Left - design.Left) <= 8 || Math.Abs(ours.Right - design.Right) <= 8);
    });

    [Theory]
    [InlineData("settings/01-home", "Practise again")]
    [InlineData("settings/02-activity", "Search what it did")]
    [InlineData("settings/04-general", "Test")]
    [InlineData("settings/05-dictation", "Tidy")]
    [InlineData("settings/06-your-words", "Words")]
    [InlineData("settings/13-your-words-fixes", "Fixes")]
    [InlineData("settings/15-edit-a-word", "How it’s written")]
    [InlineData("settings/16-change-gestures", "Put back as they were")]
    [InlineData("settings/17-about", "See all licences")]
    [InlineData("set-up/01-welcome", "Get started")]
    [InlineData("set-up/02-sign-in", "Profile ID")]
    [InlineData("set-up/08-your-privacy", "Keep a list of what it did")]
    [InlineData("set-up/09-your-words", "Type a name or word")]
    [InlineData("set-up/12-windows-permission-messages", "Say “allow” and the number on screen")]
    [InlineData("set-up/15-talk-key", "Next")]
    [InlineData("set-up/18-practise-a-command-waiting", "Skip")]
    [InlineData("set-up/21-practise-numbers", "Italic")]
    [InlineData("set-up-problems/05-no-internet", "Carry on without it")]
    [InlineData("set-up-problems/08-microphone-blocked", "Microphone access")]
    public void A_screen_starts_at_its_first_control(string name, string control) => Wpf.Run(() => InWindow(WindowFor(name), () => Assert.Equal(control, Focused)));

    [Fact]
    public void The_menu_works_with_the_arrow_keys() => Wpf.Run(() =>
    {
        var window = new MainWindow(new MainView("settings/04-general"));
        InWindow(window, () =>
        {
            var shell = window.View.Shell;
            // From the first control back: the top bar, and then the page that is open.
            for (var i = 0; i < 5; i++) Press(Key.Tab, ModifierKeys.Shift);
            Assert.Equal("General", Focused);
            Press(Key.Down);
            Assert.Equal(("Dictation", "settings/04-general"), (Focused, shell.Current.Screen));
            Press(Key.End);
            Assert.Equal("Priya", Focused);
            Press(Key.Down);
            Assert.Equal("Home", Focused);
            Press(Key.Down);
            Press(Key.Enter);
            Assert.Equal(("Search what it did", "settings/02-activity"), (Focused, shell.Current.Screen));
        });
    });

    [Fact]
    public void Arrow_keys_choose_in_a_group() => Wpf.Run(() =>
    {
        var window = new MainWindow(new MainView("settings/04-general"));
        InWindow(window, () =>
        {
            Look.All<RadioButton>(window).Single(b => Equals(b.Content, "Top")).Focus();
            Press(Key.Right);
            Assert.Equal(("Bottom", "Bottom"), (Focused, window.View.Shell.App.BarPosition.Selected.Name));
            Press(Key.Right);
            Assert.Equal("Top", window.View.Shell.App.BarPosition.Selected.Name);
            // One stop for the whole group.
            Press(Key.Tab);
            Assert.Equal("Sounds", Focused);
            Press(Key.Space);
            Assert.False(window.View.Shell.App.Sounds.IsOn);
        });
        var setUp = new SetUpWindow(new SetUpView("set-up/12-windows-permission-messages"));
        InWindow(setUp, () =>
        {
            Press(Key.Down);
            Assert.Equal("Eyebrows", setUp.View.SetUp.Answer.Selected.Name);
        });
    });

    [Fact]
    public void Enter_goes_all_the_way_through_set_up() => Wpf.Run(() =>
    {
        var window = new SetUpWindow(new SetUpView());
        InWindow(window, () =>
        {
            var setUp = window.View.SetUp;
            // Written down when a page opens: on a busy PC the ones that move on by themselves are gone before a look at them.
            var seen = new List<string> { "01" };
            setUp.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SetUpViewModel.Current)) seen.Add(setUp.CurrentScreen["set-up/".Length..][..2]);
            };
            try
            {
                SetUpView.Hurry = 50;
                while (setUp.CurrentScreen != "set-up/25-face-and-hands" && seen.Count < 40)
                {
                    if (setUp.Current!.MovesOnTo is { } next) SetUpTests.Until(() => setUp.CurrentScreen == next);
                    else Press(Key.Enter);
                }
            }
            finally
            {
                SetUpView.Hurry = 1;
            }
            Assert.Equal("01 02 04 05 07 08 09 10 11 12 13 14 15 16 17 18 19 20 21 22 23 24 25", string.Join(' ', seen));
            // Nothing was changed on the way.
            Assert.Equal(("Italic", 4, "Say"), (setUp.Practice.Selected.Name, setUp.Words.Count, setUp.Answer.Selected.Name));
        });
    });

    [Fact]
    public void Enter_in_a_box_adds_what_is_in_it() => Wpf.Run(() =>
    {
        var setUp = new SetUpWindow(new SetUpView("set-up/09-your-words"));
        InWindow(setUp, () =>
        {
            Type("Sreelakshmi");
            Press(Key.Enter);
            Assert.Equal(("set-up/09-your-words", "Sreelakshmi"), (setUp.View.SetUp.CurrentScreen, setUp.View.SetUp.Words[^1]));
            Press(Key.Enter);
            Assert.Equal("set-up/10-your-apps", setUp.View.SetUp.CurrentScreen);
            // The space bar is for the card, and Enter for the window.
            Press(Key.Space);
            Assert.False(setUp.View.SetUp.Apps[0].Use.IsOn);
            Press(Key.Enter);
            Assert.Equal("set-up/11-permissions", setUp.View.SetUp.CurrentScreen);
        });
        var main = new MainWindow(new MainView("settings/06-your-words"));
        InWindow(main, () =>
        {
            Press(Key.Tab);
            Assert.Equal("Name or word", Focused);
            Type("Sreelakshmi");
            Press(Key.Enter);
            Assert.Equal("Sreelakshmi", main.View.Shell.App.YourWords.Now.Words[0].Text);
        });
    });

    [Theory]
    [InlineData("settings/15-edit-a-word", true)]
    [InlineData("settings/16-change-gestures", true)]
    [InlineData("settings/17-about", true)]
    [InlineData("settings/01-home", false)]
    [InlineData("settings/06-your-words", false)]
    [InlineData("set-up/02-sign-in", false)]
    [InlineData("set-up-problems/04-not-enough-space", false)]
    public void Esc_closes_only_the_windows_on_top(string name, bool closes) => Wpf.Run(() =>
    {
        var window = WindowFor(name);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        InWindow(window, () =>
        {
            Press(Key.Escape);
            Assert.Equal(closes, closed);
        });
    });

    [Fact]
    public void Esc_closes_a_list_before_anything_else() => Wpf.Run(() =>
    {
        var window = new MainWindow(new MainView("settings/05-dictation"));
        InWindow(window, () =>
        {
            var menu = Look.All<ComboBox>(window).Single();
            menu.Focus();
            menu.IsDropDownOpen = true;
            Stage.Wait();
            Press(Key.Escape);
            Assert.False(menu.IsDropDownOpen);

            Press(Key.F, ModifierKeys.Control);
            Type("camera");
            Press(Key.Escape);
            Assert.Equal("", window.View.Shell.SearchText);
            Assert.True(window.IsVisible);
        });
    });

    [Fact]
    public void Removing_a_row_keeps_the_place_in_the_list() => Wpf.Run(() =>
    {
        var window = new MainWindow(new MainView("settings/06-your-words"));
        InWindow(window, () =>
        {
            Look.All<Button>(window).Single(b => NameOf(b) == "Remove Bengaluru").Focus();
            Press(Key.Space);
            Assert.Equal("Remove Karthik", Focused);
            Press(Key.Enter);
            Assert.Equal("Remove ThinkPad", Focused);
            Press(Key.Enter);
            Assert.Equal("Remove Priya", Focused);
            // The last one: on to what comes after the list.
            Press(Key.Enter);
            Assert.Equal("Ignore", Focused);
            Press(Key.Enter);
            Assert.Equal("Import", Focused);
        });
        var setUp = new SetUpWindow(new SetUpView("set-up/09-your-words"));
        InWindow(setUp, () =>
        {
            Look.All<Button>(setUp).Single(b => NameOf(b) == "Remove Priya").Focus();
            Press(Key.Space);
            Assert.Equal("Remove Rahul", Focused);
        });
    });

    [Fact]
    public void The_keyboard_goes_back_to_the_button_that_opened_a_window() => Wpf.Run(() =>
    {
        var window = new MainWindow(new MainView("settings/10-updates"));
        InWindow(window, () =>
        {
            Called(window, "Open").Focus();
            var (on, top) = ("", (Window?)null);
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
            {
                (on, top) = (Focused, Window.GetWindow((DependencyObject)Keyboard.FocusedElement));
                Press(Key.Escape);
            });
            // This waits until the window on top is closed, as in the app.
            var show = Windows.ShowOnTop;
            Windows.ShowOnTop = opened => opened.ShowDialog();
            try
            {
                Press(Key.Enter);
            }
            finally
            {
                Windows.ShowOnTop = show;
            }
            Assert.Equal("See all licences", on);
            Assert.IsType<DialogWindow>(top);
            Assert.Equal("Open", Focused);
        });
    });

    [Fact]
    public void A_search_result_gets_the_keyboard_at_its_own_control() => Wpf.Run(() =>
    {
        var window = new MainWindow(new MainView());
        InWindow(window, () =>
        {
            Press(Key.F, ModifierKeys.Control);
            Assert.Equal("Search settings", Focused);
            Type("sounds");
            Press(Key.Enter);
            Assert.Equal(("settings/04-general", "Sounds"), (window.View.Shell.Current.Screen, Focused));
        });
    });

    /// <summary>Puts words in the box that has the keyboard.</summary>
    private static void Type(string words)
    {
        Assert.IsType<TextBox>(Keyboard.FocusedElement).Text = words;
        Stage.Wait();
    }

    private static IEnumerable<AutomationPeer> Heard(UIElement element)
    {
        return Walk(UIElementAutomationPeer.CreatePeerForElement(element));

        static IEnumerable<AutomationPeer> Walk(AutomationPeer peer)
        {
            if (peer.IsControlElement()) yield return peer;
            foreach (var child in peer.GetChildren() ?? []) foreach (var deeper in Walk(child)) yield return deeper;
        }
    }
}
