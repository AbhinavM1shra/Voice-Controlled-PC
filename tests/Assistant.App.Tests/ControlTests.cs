using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Assistant.App.Screens;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>Step 2: the controls look like the design's sheets and behave like the WPF controls they are made from.</summary>
public class ControlTests
{
    public static TheoryData<string> BuiltSheets => [.. ScreenList.All.Where(s => s.IsSheet && s.IsBuilt && LayoutFile.Names.Contains(s.Name)).Select(s => s.Name)];

    public static TheoryData<string> OurSheets => ["controls/our-controls", "controls/our-states"];

    [Theory]
    [MemberData(nameof(BuiltSheets))]
    public void A_control_sheet_is_like_the_design(string name) => Wpf.Run(() =>
    {
        var screen = ScreenList.Find(name)!;
        using var stage = new Stage(screen.Draw!(), screen.Width, screen.Height);
        var (light, dark) = (ThemeManager.Load(ColorSet.Light), ThemeManager.Load(ColorSet.Dark));
        // The light half is on the left. The sheets name whole controls, so take those too ("Selected=Yes, Theme=Light").
        var items = LayoutFile.Read(name).Select(i => i.Depth == 1 ? i with { Rest = $"control: {Kind(name)} ()" } : i);
        // In BarTableTests and BarSceneTests: not all states of the bar are built, and a few words are others.
        if (name is "controls/11-status-bar" or "controls/13-confirmation-card") return;
        Assert.Empty(Look.Differences(stage.View, items, i => i.Bounds.X < screen.Width / 2 ? light : dark));

        static string Kind(string sheet) => sheet switch
        {
            "controls/01-button" => "Button",
            "controls/04-toggle" => "Toggle",
            "controls/05-tick-box" => "Tick box",
            "controls/08-menu-item" => "Menu item",
            "controls/09-choice-card" => "Choice card",
            _ => "Other",
        };
    });

    [Theory]
    [MemberData(nameof(BuiltSheets))]
    [MemberData(nameof(OurSheets))]
    public void A_control_sheet_draws_without_wpf_errors(string name) => Wpf.Run(() =>
    {
        using var errors = new WpfErrors();
        var screen = ScreenList.Find(name)!;
        Pictures.Draw(screen, 1);
        Pictures.Draw(screen, 1.5);
        errors.AssertNone();
    });

    /// <summary>A DynamicResource with a wrong key is no error in WPF: the thing is just not coloured. So look the keys up here.</summary>
    [Fact]
    public void Every_resource_key_in_the_xaml_exists() => Wpf.Run(() =>
    {
        var folders = ((string[])["Assistant.Theme", "Assistant.Bar", "Assistant.App"]).Select(p => Path.Combine(Repo.Root, "src", p)).ToArray();
        var files = folders.SelectMany(f => Directory.EnumerateFiles(f, "*.xaml", SearchOption.AllDirectories)).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\")).ToList();
        Assert.True(files.Count >= 13);
        var missing = new List<string>();
        foreach (var file in files)
        {
            var xaml = File.ReadAllText(file);
            var own = Regex.Matches(xaml, "x:Key=\"([^\"{]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
            foreach (Match m in Regex.Matches(xaml, @"\{(?:Dynamic|Static)Resource ([A-Za-z0-9.]+)\}"))
                if (!own.Contains(m.Groups[1].Value) && Wpf.App.TryFindResource(m.Groups[1].Value) is null) missing.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}");
        }
        Assert.Empty(missing);
    });

    [Fact]
    public void Every_control_that_takes_the_focus_has_a_name_and_a_ring() => Wpf.Run(() =>
    {
        using var stage = new Stage(ControlSheets.OurControls(), 1240, 960);
        var controls = Look.All<Control>(stage.View).Where(c => c.Focusable && c.IsTabStop).ToList();
        Assert.True(controls.Count > 20);
        foreach (var control in controls)
        {
            var name = UIElementAutomationPeer.CreatePeerForElement(control)?.GetName();
            Assert.False(string.IsNullOrWhiteSpace(name) && control is not TextBox { Text.Length: > 0 }, $"{control} has no name");
            Assert.True(control.FocusVisualStyle is not null, $"{control} has no focus ring");
        }
    });

    [Fact]
    public void A_control_in_a_row_is_called_like_the_row() => Wpf.Run(() =>
    {
        var toggle = new CheckBox { Style = (Style)Wpf.App.FindResource("Toggle") };
        var row = new SettingsRow { Title = "Hands-free", Help = "Listens all the time", Content = new Stack { Children = { toggle } } };
        using var stage = new Stage(row, 400, 80);
        Assert.Equal("Hands-free", AutomationProperties.GetName(toggle));
        Assert.Equal("Listens all the time", AutomationProperties.GetHelpText(toggle));

        // Screen readers and voice commands can switch it.
        var peer = UIElementAutomationPeer.CreatePeerForElement(toggle);
        ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
        Assert.True(toggle.IsChecked);
    });

    [Fact]
    public void The_line_is_under_every_row_but_the_last_one_shown() => Wpf.Run(() =>
    {
        var rows = Enumerable.Range(1, 4).Select(i => new SettingsRow { Title = $"Row {i}" }).ToArray();
        var list = new RowList();
        foreach (var row in rows) list.Children.Add(row);
        using var stage = new Stage(list, 400, 400);
        Assert.Equal([true, true, true, false], rows.Select(Line));

        rows[3].Visibility = Visibility.Collapsed;
        stage.View.UpdateLayout();
        Assert.Equal([true, true, false], rows.Take(3).Select(Line));

        list.Children.Remove(rows[2]);
        stage.View.UpdateLayout();
        Assert.Equal([true, false], rows.Take(2).Select(Line));

        static bool Line(SettingsRow row) => ((Border)row.Template.FindName("Line", row)).Visibility == Visibility.Visible;
    });

    [Fact]
    public void The_line_also_works_in_a_list_that_changes() => Wpf.Run(() =>
    {
        var words = new System.Collections.ObjectModel.ObservableCollection<string> { "Priya", "Karthik" };
        var template = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(SettingsRow)) };
        template.VisualTree.SetBinding(SettingsRow.TitleProperty, new System.Windows.Data.Binding());
        var list = new ItemsControl { ItemsSource = words, ItemTemplate = template, ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(RowList))) };
        using var stage = new Stage(list, 400, 400);
        Assert.Equal(["Priya True", "Karthik False"], Lines());

        words.Add("ThinkPad");
        stage.View.UpdateLayout();
        Assert.Equal(["Priya True", "Karthik True", "ThinkPad False"], Lines());

        string[] Lines() => [.. Look.All<SettingsRow>(list).Select(r => $"{r.Title} {RowList.GetHasLine(r)}")];
    });

    [Fact]
    public void Filling_children_share_what_the_others_leave() => Wpf.Run(() =>
    {
        Border a = new() { Height = 10 }, b = new() { Height = 10 }, c = new() { Width = 60, Height = 20 };
        Stack.SetFill(a, true);
        Stack.SetFill(b, true);
        using var stage = new Stage(new Stack { Orientation = Orientation.Horizontal, Gap = 8, Children = { a, b, c, new Border { Visibility = Visibility.Collapsed, Width = 99 } } }, 276, 40);
        Assert.Equal(100, a.ActualWidth);
        Assert.Equal(100, b.ActualWidth);
        Assert.Equal(new Rect(216, 10, 60, 20), Look.Bounds(c, stage.View));
    });

    [Theory]
    [InlineData(0, "Now,Later,Later")]
    [InlineData(1, "Done,Now,Later")]
    [InlineData(2, "Done,Done,Now")]
    public void The_step_bar_colours_the_line_up_to_now(int current, string states) => Wpf.Run(() =>
    {
        var bar = new StepBar { Names = ["Start", "Practise", "Finish"], Current = current };
        Assert.Equal(states, string.Join(",", bar.Steps!.Select(s => s.State)));
        Assert.Equal([false, true, true], bar.Steps!.Select(s => s.HasLeft));
        Assert.Equal([true, true, false], bar.Steps!.Select(s => s.HasRight));
        Assert.All(bar.Steps!, s => Assert.Equal(s.Number - 1 <= current, s.LeftDone));
        Assert.All(bar.Steps!, s => Assert.Equal(s.Number - 1 < current, s.RightDone));
        Assert.StartsWith($"Step {current + 1} of 3", AutomationProperties.GetName(bar));
    });

    [Fact]
    public void A_password_is_in_one_box_at_a_time_and_gone_when_the_field_goes() => Wpf.Run(() =>
    {
        var field = new PasswordField();
        PasswordBox hidden;
        TextBox shown;
        using (var stage = new Stage(field, 300, 40))
        {
            hidden = (PasswordBox)field.Template.FindName("PART_Hidden", field);
            shown = (TextBox)field.Template.FindName("PART_Shown", field);
            var show = (ToggleButton)field.Template.FindName("PART_Show", field);
            Assert.False(field.HasText);

            var typed = new string('x', 5);
            hidden.Password = typed;
            Assert.True(field.HasText);
            Assert.Equal("", shown.Text);
            Assert.Equal("Show password", AutomationProperties.GetName(show));

            show.IsChecked = true;
            Assert.Equal((0, 5), (hidden.SecurePassword.Length, shown.Text.Length));
            Assert.True(shown.IsVisible && !hidden.IsVisible);
            Assert.False(shown.CanUndo);
            Assert.Equal("Hide password", AutomationProperties.GetName(show));

            show.IsChecked = false;
            Assert.Equal((5, 0), (hidden.SecurePassword.Length, shown.Text.Length));
            show.IsChecked = true;
        }
        Stage.Wait();
        Assert.Equal((0, 0), (hidden.SecurePassword.Length, shown.Text.Length));
        Assert.False(field.HasText);
    });

    /// <summary>Nothing outside the field can read what was typed: it has no public text, only "something is typed".</summary>
    /// <summary>Also while the user looks at it: for screen readers and our own voice control it is a password, so it is not read, dictated into or kept.</summary>
    [Fact]
    public void A_shown_password_is_still_a_password_for_everybody_else() => Wpf.Run(() =>
    {
        var field = new PasswordField();
        var window = new Window { Content = field, Width = 300, Height = 120 };
        Hands.InWindow(window, () =>
        {
            Look.All<PasswordBox>(field).Single().Password = "blue-kettle-7";
            Look.All<ToggleButton>(field).Single().IsChecked = true;
            Stage.Wait();
            var shown = Look.All<TextBox>(field).Single(t => t.IsVisible);
            Assert.Equal("blue-kettle-7", shown.Text);
            var peer = UIElementAutomationPeer.CreatePeerForElement(shown);
            Assert.True(peer.IsPassword());
            Assert.Null(peer.GetPattern(PatternInterface.Value));
            Assert.Null(peer.GetPattern(PatternInterface.Text));
            var read = Engine.OwnWindowReader.Read(window.Dispatcher, new System.Windows.Interop.WindowInteropHelper(window).Handle)!;
            Assert.DoesNotContain("kettle", System.Text.Json.JsonSerializer.Serialize(read));
        });
    });

    [Fact]
    public void The_password_field_gives_nothing_away()
    {
        var own = typeof(PasswordField).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => m is not MethodInfo { IsSpecialName: true }).Select(m => m.Name).Order();
        Assert.Equal([".ctor", "Clear", "HasText", "HasTextProperty", "OnApplyTemplate", "Password"], own);
        // It can be asked for, and only that: nothing can be bound to it.
        Assert.Null(typeof(PasswordField).GetField("PasswordProperty"));
        Assert.False(typeof(PasswordField).GetProperty("Password")!.CanWrite);
        var fields = typeof(PasswordField).GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(f => f.FieldType);
        Assert.DoesNotContain(fields, t => t == typeof(string) || t == typeof(System.Security.SecureString));
    }

    [Theory]
    [InlineData("Toggle", typeof(CheckBox))]
    [InlineData("TickBox", typeof(CheckBox))]
    [InlineData("ChoiceCard", typeof(RadioButton))]
    [InlineData("ChoiceButton", typeof(RadioButton))]
    [InlineData("MenuButton", typeof(RadioButton))]
    [InlineData("Button.Primary", typeof(Button))]
    [InlineData("Button.SecondarySmall", typeof(Button))]
    [InlineData("Button.Icon", typeof(Button))]
    public void The_pointer_and_turning_off_change_the_look(string style, Type type) => Wpf.Run(() =>
    {
        var control = (ButtonBase)Activator.CreateInstance(type)!;
        control.Style = (Style)Wpf.App.FindResource(style);
        using var stage = new Stage(new Grid { Children = { control } }, 300, 80);
        var over = (UIElement)control.Template.FindName("Over", control);
        Assert.Equal(0, over.Opacity);

        // These two are read-only outside WPF, because they follow the real mouse.
        Set("IsMouseOverPropertyKey", typeof(UIElement), true);
        Assert.Equal(0.08, over.Opacity);
        Set("IsPressedPropertyKey", typeof(ButtonBase), true);
        Assert.Equal(0.12, over.Opacity);
        Set("IsPressedPropertyKey", typeof(ButtonBase), false);
        Set("IsMouseOverPropertyKey", typeof(UIElement), false);
        Assert.Equal(0, over.Opacity);
        control.IsEnabled = false;
        Assert.Equal(0.4, control.Opacity);

        void Set(string key, Type owner, bool value) =>
            control.SetValue((DependencyPropertyKey)owner.GetField(key, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!, value);
    });
}
