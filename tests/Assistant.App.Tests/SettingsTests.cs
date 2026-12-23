using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Assistant.App.Dialogs;
using Assistant.App.Pretend;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>Step 4: the settings pages, their lists, and the windows that open on top.</summary>
public class SettingsTests
{
    public static TheoryData<string> Screens => [.. ScreenList.All.Where(s => s.Name.StartsWith("settings/", StringComparison.Ordinal)).Select(s => s.Name)];

    // The buttons without a link that the brief does want to work: the lists, and the two of "Edit a word".
    private static readonly string[] Working = ["Button / Add", "Button / Ignore", "Button / Edit"];

    /// <summary>Every text, button, switch, drop-down, chip and icon: its place, size, font, colour and state.</summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public void A_screen_is_like_the_design(string name) => Wpf.Run(() =>
    {
        try
        {
            foreach (var (appearance, set) in ((Appearance, ColorSet)[])[(Appearance.Light, ColorSet.Light), (Appearance.Dark, ColorSet.Dark)])
            {
                Wpf.App.Theme.Appearance = appearance;
                using var errors = new WpfErrors();
                var screen = ScreenList.Find(name)!;
                using var stage = new Stage(screen.Draw!(), screen.Width, screen.Height);
                var colors = ThemeManager.Load(set);
                Assert.Empty(Look.Differences(stage.View, Inside(name), _ => colors));
                errors.AssertNone();
            }
        }
        finally
        {
            Wpf.App.Theme.Appearance = Appearance.Light;
        }
    });

    /// <summary>The layout files don't have the words in a drop-down. These are from the pictures.</summary>
    [Theory]
    [InlineData("settings/02-activity", "30 days")]
    [InlineData("settings/04-general", "Default")]
    [InlineData("settings/05-dictation", "1,000,000")]
    [InlineData("settings/07-face-and-hands", "Built-in")]
    [InlineData("settings/08-permissions", "“Allow” and the number|Ask me every time")]
    [InlineData("settings/09-privacy", "30 days")]
    [InlineData("settings/10-updates", "Every 6 hours")]
    public void A_drop_down_has_the_words_of_the_picture(string name, string words) => Wpf.Run(() =>
    {
        using var stage = Open(name);
        var menus = Look.All<ComboBox>(stage.View).ToList();
        Assert.Equal(words, string.Join('|', menus.Select(m => m.SelectedItem)));
        Assert.Equal(words, string.Join('|', menus.Select(m => Look.All<TextBlock>(m).Single().Text)));
        Assert.All(menus, m => Assert.True(m.Items.Count > 1));
    });

    /// <summary>Clicks every button of a page: it opens what the design says, or shows the tip "Not working yet".</summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public void Every_button_opens_its_screen_or_says_not_yet(string name) => Wpf.Run(() =>
    {
        var buttons = Inside(name).Where(i => i.Name.StartsWith("Button / ", StringComparison.Ordinal) && !Working.Contains(i.Name)).ToList();
        var stage = Open(name);
        foreach (var item in buttons)
        {
            // The click before this one can have opened another page.
            if (Page(stage) is { } now && now != name)
            {
                stage.Dispose();
                stage = Open(name);
            }
            var opened = new List<string>();
            var tips = new List<ToolTip>();
            using var catching = new Catch(opened, tips);
            Click(Look.ButtonAt(stage.View, item));
            Assert.Equal(stage.View is DialogView && item.Name is "Button / Cancel" or "Button / Save" ? 0 : 1, opened.Count + tips.Count + (Page(stage) is { } page && page != name ? 1 : 0));
            if (item.Opens is { } link && ScreenList.Find(link)!.IsBuilt && stage.View is MainView) Assert.Equal(link, opened.SingleOrDefault() ?? Page(stage));
            else Assert.Empty(opened);
        }
        stage.Dispose();
    });

    [Theory]
    [MemberData(nameof(Screens))]
    public void Every_control_has_a_name(string name) => Wpf.Run(() =>
    {
        using var stage = Open(name);
        var controls = Look.All<Control>(stage.View).Where(c => c.Focusable && c.IsTabStop && c is not ScrollViewer).ToList();
        Assert.NotEmpty(controls);
        Assert.All(controls, c => Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(c)?.GetName()), $"{c} at {Look.Bounds(c, stage.View)} has no name"));
        // Two switches or drop-downs with the same name could not be told apart by voice.
        var names = controls.Where(c => c is CheckBox or ComboBox or Slider).Select(c => AutomationProperties.GetName(c)).ToList();
        Assert.Equal(names.Distinct(), names);
    });

    [Fact]
    public void The_names_are_the_words_of_the_row() => Wpf.Run(() =>
    {
        using var privacy = Open("settings/09-privacy");
        var tick = Look.All<CheckBox>(privacy.View).Single(c => Look.Bounds(c, privacy.View).Width < 30);
        Assert.Equal("Use my data to train your models", AutomationProperties.GetName(tick));
        Assert.StartsWith("Saves your choice.", AutomationProperties.GetHelpText(tick), StringComparison.Ordinal);
        Assert.Equal("What it did", AutomationProperties.GetName(Look.All<ComboBox>(privacy.View).Single()));

        using var words = Open("settings/06-your-words");
        Assert.Equal(["Remove Priya", "Remove Bengaluru", "Remove Karthik", "Remove ThinkPad"], Look.All<Button>(words.View).Select(AutomationProperties.GetName).Where(n => n.StartsWith("Remove", StringComparison.Ordinal)));
        using var phrases = Open("settings/14-your-words-my-phrases");
        Assert.Contains("Remove “Make it louder”", Look.All<Button>(phrases.View).Select(AutomationProperties.GetName));
    });

    [Fact]
    public void What_is_changed_stays_changed() => Wpf.Run(() =>
    {
        using var stage = Open("settings/04-general");
        var shell = ((MainView)stage.View).Shell;
        Look.All<CheckBox>(stage.View).Single(c => AutomationProperties.GetName(c) == "Hands-free").IsChecked = true;
        Look.All<ComboBox>(stage.View).Single().SelectedIndex = 2;
        Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Bottom")).IsChecked = true;
        Assert.False(Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Top")).IsChecked);

        shell.Open("settings/09-privacy");
        stage.View.UpdateLayout();
        Stage.Wait();
        Look.All<ComboBox>(stage.View).Single().SelectedIndex = 0;
        // The same setting on another page.
        shell.Open("settings/02-activity");
        stage.View.UpdateLayout();
        Assert.Equal("7 days", Look.All<ComboBox>(stage.View).Single().SelectedItem.ToString());

        shell.Open("settings/04-general");
        stage.View.UpdateLayout();
        Assert.True(Look.All<CheckBox>(stage.View).Single(c => AutomationProperties.GetName(c) == "Hands-free").IsChecked);
        Assert.Equal("Headset", Look.All<ComboBox>(stage.View).Single().SelectedItem.ToString());
        Assert.True(Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Bottom")).IsChecked);
        Assert.Equal("Headset", shell.App.Microphone.Selected.Name);
        Assert.True(shell.App.HandsFree.IsOn);
    });

    [Fact]
    public void Appearance_changes_the_colours() => Wpf.Run(() =>
    {
        try
        {
            using var stage = Open("settings/04-general");
            Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Dark")).IsChecked = true;
            Assert.Equal((Appearance.Dark, ColorSet.Dark), (Wpf.App.Theme.Appearance, Wpf.App.Theme.Current));
            Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Light")).IsChecked = true;
            Assert.Equal(ColorSet.Light, Wpf.App.Theme.Current);
            Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Windows")).IsChecked = true;
            Assert.Equal(Appearance.Windows, Wpf.App.Theme.Appearance);
        }
        finally
        {
            Wpf.App.Theme.Appearance = Appearance.Light;
        }
    });

    [Theory]
    [InlineData("", "All", 5)]
    [InlineData("", "Commands", 4)]
    [InlineData("", "Dictation", 1)]
    [InlineData("word", "All", 2)]
    [InlineData("word", "Commands", 1)]
    [InlineData("click send", "All", 1)]
    [InlineData("notepad", "Commands", 0)]
    public void Activity_can_be_filtered_and_searched(string text, string filter, int count) => Wpf.Run(() =>
    {
        using var stage = Open("settings/02-activity");
        Look.All<TextBox>(stage.View).Single(b => Ui.GetHint(b) == "Search what it did").Text = text;
        Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, filter) && b.DataContext is Choice.Option).IsChecked = true;
        Stage.Wait();
        stage.View.UpdateLayout();
        Assert.Equal(count, Look.All<SettingsRow>(stage.View).Count(r => r.DataContext is ActivityItem));
        Assert.Equal(count == 0, Look.All<TextBlock>(stage.View).Any(t => t.Text == "Nothing found"));
    });

    [Fact]
    public void A_word_can_be_added_and_removed() => Wpf.Run(() =>
    {
        using var stage = Open("settings/06-your-words");
        var boxes = Look.All<TextBox>(stage.View).Where(b => b.Name != "Search").ToList();
        var add = Look.All<Button>(stage.View).First(b => Equals(b.Content, "Add"));
        Click(add);
        Assert.Equal(["Priya", "Bengaluru", "Karthik", "ThinkPad"], Rows());

        (boxes[0].Text, boxes[1].Text) = ("  Sreelakshmi ", "shree luck shmee");
        Click(add);
        Assert.Equal(["Sreelakshmi", "Priya", "Bengaluru", "Karthik", "ThinkPad"], Rows());
        Assert.Equal("Other. Sounds like “shree luck shmee”", Look.All<SettingsRow>(stage.View).First().Help);
        Assert.Equal(("", ""), (boxes[0].Text, boxes[1].Text));

        // The same word again only comes back up.
        boxes[0].Text = "karthik";
        Click(add);
        Assert.Equal(["Karthik", "Sreelakshmi", "Priya", "Bengaluru", "ThinkPad"], Rows());

        Click(Look.All<Button>(stage.View).Single(b => AutomationProperties.GetName(b) == "Remove Priya"));
        Assert.Equal(["Karthik", "Sreelakshmi", "Bengaluru", "ThinkPad"], Rows());

        // "Suggested": Add makes it a word.
        Click(Look.All<Button>(stage.View).Last(b => Equals(b.Content, "Add")));
        Assert.Equal(["Deepika", "Karthik", "Sreelakshmi", "Bengaluru", "ThinkPad"], Rows());
        Assert.Single(Look.All<TextBlock>(stage.View), t => t.Text == "Nothing here yet");

        string[] Rows()
        {
            Stage.Wait();
            stage.View.UpdateLayout();
            return [.. Look.All<SettingsRow>(stage.View).Where(r => r.DataContext is Word).Select(r => r.Title)];
        }
    });

    [Theory]
    [InlineData("settings/12-your-words-apps", "Remove Outlook", "Outlook")]
    [InlineData("settings/13-your-words-fixes", "Remove Ramon becomes Rahul", "Ramon becomes Rahul")]
    [InlineData("settings/13-your-words-fixes", "Remove Buddha becomes B402", "Buddha becomes B402")]
    [InlineData("settings/14-your-words-my-phrases", "Remove “Make it louder”", "“Make it louder”")]
    public void The_other_lists_can_be_shortened(string name, string button, string row) => Wpf.Run(() =>
    {
        using var stage = Open(name);
        Assert.Contains(row, Look.All<SettingsRow>(stage.View).Select(r => r.Title));
        Click(Look.All<Button>(stage.View).Single(b => AutomationProperties.GetName(b) == button));
        Stage.Wait();
        stage.View.UpdateLayout();
        Assert.DoesNotContain(row, Look.All<SettingsRow>(stage.View).Select(r => r.Title));
    });

    [Fact]
    public void Edit_opens_that_word_and_only_Save_changes_it() => Wpf.Run(() =>
    {
        using var stage = Open("settings/06-your-words");
        var edit = Look.All<Button>(stage.View).Where(b => Equals(b.Content, "Edit")).ElementAt(2);
        var before = DialogWindow.Open;
        try
        {
            foreach (var (press, expected) in ((string, string)[])[("Cancel", "Karthik Name. Heard wrong twice this week"), ("Save", "Kartik Work word. Sounds like “car tick”. Heard wrong twice this week")])
            {
                DialogWindow.Open = window =>
                {
                    Assert.Equal(("settings/15-edit-a-word", ResizeMode.NoResize, 560, 560), (window.Screen, window.ResizeMode, window.Width, window.Height));
                    var view = (EditWordView)window.Content;
                    window.Content = null;
                    using var dialog = new Stage(view, 560, 560);
                    var boxes = Look.All<TextBox>(view).ToList();
                    Assert.Equal(["Karthik", ""], boxes.Select(b => b.Text));
                    Assert.Contains(Look.All<TextBlock>(view), t => t.Text == "It typed “Karthik”");
                    var save = Look.All<Button>(view).Single(b => Equals(b.Content, "Save"));
                    boxes[0].Text = " ";
                    Assert.False(save.IsEnabled);
                    (boxes[0].Text, boxes[1].Text) = ("Kartik", "car tick");
                    Assert.True(save.IsEnabled);
                    Look.All<RadioButton>(view).Single(b => Equals(b.Content, "Work word")).IsChecked = true;
                    Click(Look.All<Button>(view).Single(b => Equals(b.Content, press)));
                };
                Click(edit);
                Stage.Wait();
                stage.View.UpdateLayout();
                var row = Look.All<SettingsRow>(stage.View).Where(r => r.DataContext is Word).ElementAt(2);
                Assert.Equal(expected, $"{row.Title} {row.Help}");
            }
        }
        finally
        {
            DialogWindow.Open = before;
        }
    });

    [Fact]
    public void Esc_closes_a_window_on_top() => Wpf.Run(() =>
    {
        var window = new DialogWindow("settings/16-change-gestures", (DialogView)ScreenList.Find("settings/16-change-gestures")!.Draw!())
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
        };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        Stage.Wait();
        Assert.Equal(("Change gestures", ResizeMode.CanResize), (window.Title, window.ResizeMode));
        var esc = Assert.Single(window.InputBindings.OfType<KeyBinding>());
        Assert.Equal((Key.Escape, ModifierKeys.None), (esc.Key, esc.Modifiers));
        esc.Command.Execute(null);
        Assert.True(closed);
    });

    [Fact]
    public void A_search_result_in_a_closed_tab_opens_the_tab() => Wpf.Run(() =>
    {
        using var stage = Open("settings/01-home");
        var view = (MainView)stage.View;
        view.Shell.SearchText = "real words";
        view.Open(view.Shell.Results[0]);
        Stage.Wait();
        view.UpdateLayout();
        Assert.Equal("settings/13-your-words-fixes", Page(stage));
        Assert.Contains(Look.All<SettingsRow>(view), r => r.Title == "Real words are only changed when it’s sure");
    });

    [Fact]
    public void Two_windows_with_pretend_data_don_t_share_it()
    {
        var (a, b) = (new PretendApp(), new PretendApp());
        a.HandsFree.IsOn = true;
        a.Words.Clear();
        a.FaceSigns[0].Use.IsOn = false;
        Assert.False(b.HandsFree.IsOn);
        Assert.Equal(4, b.Words.Count);
        Assert.Equal(6, b.FaceSigns.Concat(b.HandSigns).Concat(b.MoreHandSigns).Count(g => g.Use.IsOn));
    }

    private static Stage Open(string name)
    {
        var screen = ScreenList.Find(name)!;
        return new Stage(screen.Draw!(), screen.Width, screen.Height);
    }

    /// <summary>What a layout file says about the inside of the page or window, without what is around it.</summary>
    private static List<LayoutItem> Inside(string name)
    {
        var items = LayoutFile.Read(name);
        // A small window has its own title bar in the file; "Change gestures" says that it is like Home's.
        return items.Any(i => i is { Name: "Title bar" } && !i.Rest.StartsWith("the same as", StringComparison.Ordinal)) && name != "settings/01-home"
            ? [.. items] : [.. items.SkipWhile(i => i.Name != "Page")];
    }

    /// <summary>The file name of the page that is open, with its tab.</summary>
    private static string? Page(Stage stage) => stage.View is not MainView { Shell: var shell } ? null
        : shell.Current.View.DataContext is YourWordsViewModel words ? YourWordsViewModel.Screens[words.Tab] : shell.Current.Screen;

    private static void Click(ButtonBase button)
    {
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        button.Command?.Execute(button.CommandParameter);
    }

    /// <summary>Catches the windows and tips that would open, so that nothing appears on the screen.</summary>
    private sealed class Catch : IDisposable
    {
        private readonly Action<DialogWindow> _window = DialogWindow.Open;
        private readonly Action<ToolTip> _tip = NotYet.Open;

        public Catch(List<string> windows, List<ToolTip> tips)
        {
            DialogWindow.Open = window => windows.Add(window.Screen);
            NotYet.Open = tips.Add;
        }

        public void Dispose() => (DialogWindow.Open, NotYet.Open) = (_window, _tip);
    }
}
