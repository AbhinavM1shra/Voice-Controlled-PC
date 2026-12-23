using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Assistant.Theme;

namespace Assistant.App.Screens;

/// <summary>
/// The controls next to each other, light on the left and dark on the right, at the same places as in
/// design/ui-v8/controls. Only for looking at: --screen, --screens and the tests.
/// </summary>
internal static class ControlSheets
{
    // The design puts a grey behind these sheets that the app never uses, so it is not in the theme.
    private static readonly Color SheetLight = Color.FromRgb(0xE8, 0xE8, 0xE8);
    private static readonly Color SheetDark = Color.FromRgb(0x2E, 0x30, 0x38);

    public static FrameworkElement Buttons() => Sheet(444, 168, sheet =>
    {
        Put(sheet, 32, 32, Button("Label", "Button.Primary"));
        Put(sheet, 123, 32, Button("Label", "Button.PrimarySmall"));
        Put(sheet, 32, 96, Button("Label", "Button.Secondary"));
        Put(sheet, 123, 96, Button("Label", "Button.SecondarySmall"));
    });

    public static FrameworkElement Chips() => Sheet(352, 92, sheet =>
    {
        Put(sheet, 32, 32, new Chip { Content = "Chip" });
        Put(sheet, 100, 32, new Chip { Content = "Chip", Kind = ChipKind.Primary });
    });

    public static FrameworkElement Keys() => Sheet(192, 84, sheet => Put(sheet, 32, 32, new KeyCap { Content = "Esc" }));

    public static FrameworkElement Toggles() => Sheet(328, 88, sheet =>
    {
        Put(sheet, 32, 32, Styled(new CheckBox { IsChecked = true }, "Toggle"));
        Put(sheet, 94, 32, Styled(new CheckBox(), "Toggle"));
    });

    public static FrameworkElement TickBoxes() => Sheet(248, 82, sheet =>
    {
        Put(sheet, 32, 32, Styled(new CheckBox { IsChecked = true }, "TickBox"));
        Put(sheet, 74, 32, Styled(new CheckBox(), "TickBox"));
    });

    public static FrameworkElement NumberLabels() => Sheet(170, 86, sheet => Put(sheet, 32, 32, new NumberLabel { Content = "1" }));

    public static FrameworkElement MenuItems() => Sheet(2640, 280, sheet =>
    {
        (string Name, string Icon)[] pages =
        [
            ("Home", "Icon.Home"), ("Activity", "Icon.History"), ("Features", "Icon.Extension"), ("General", "Icon.Tune"), ("Dictation", "Icon.Keyboard"),
            ("Your words", "Icon.Book"), ("Face and hands", "Icon.Smiley"), ("Permissions", "Icon.Shield"), ("Privacy", "Icon.Lock"), ("Updates", "Icon.Update"),
        ];
        for (var i = 0; i < pages.Length * 2; i++)
        {
            var (name, icon) = pages[i % pages.Length];
            var item = Styled(new RadioButton { Content = name, IsChecked = i < pages.Length, Width = 232, GroupName = Guid.NewGuid().ToString() }, "MenuButton");
            item.SetResourceReference(Ui.IconProperty, icon);
            Put(sheet, 32 + i % 5 * 256, 32 + i / 5 * 60, item);
        }
    });

    public static FrameworkElement ChoiceCards() => Sheet(1248, 232, sheet =>
    {
        Put(sheet, 32, 32, Choice(true));
        Put(sheet, 32, 128, Choice(false));

        static RadioButton Choice(bool on)
        {
            var card = Styled(new RadioButton { IsChecked = on, Width = 560, GroupName = Guid.NewGuid().ToString() }, "ChoiceCard");
            Ui.SetTitle(card, "Choice");
            Ui.SetHelp(card, "What it means");
            return card;
        }
    });

    /// <summary>The controls that have no sheet in the design; there they are only drawn inside the screens.</summary>
    public static FrameworkElement OurControls() => Sheet(1240, 960, sheet =>
    {
        var all = new Stack { Gap = 20, Width = 560 };
        all.Children.Add(new StepBar { Names = ["Start", "Make it yours", "Allow and test", "Practise", "Finish"], Current = 3 });

        var tabs = new TabControl();
        foreach (var name in (string[])["Words", "Apps", "Fixes"]) tabs.Items.Add(new TabItem { Header = name });
        tabs.SelectedIndex = 0;
        all.Children.Add(tabs);

        var fields = new Stack { Orientation = Orientation.Horizontal, Gap = 8 };
        fields.Children.Add(Fill(Hint(new TextBox(), "Name or word")));
        fields.Children.Add(Fill(new TextBox { Text = "Bengaluru" }));
        fields.Children.Add(Button("Add", "Button.Primary"));
        all.Children.Add(fields);

        var more = new Stack { Orientation = Orientation.Horizontal, Gap = 8 };
        more.Children.Add(Fill(Hint(Styled(new TextBox(), "Field.Search"), "Search settings")));
        more.Children.Add(Fill(Hint(new PasswordField(), "Password")));
        more.Children.Add(IconButton("Close", "Icon.CloseOutlined"));
        all.Children.Add(more);

        all.Children.Add(new Note { Text = "Windows asks you once to allow this. Passwords are never filled in for you." });
        all.Children.Add(new Note { Text = "The ID and password don’t match.", Kind = NoteKind.Error });

        var rows = new RowList();
        rows.Children.Add(new SettingsRow { Title = "Microphone", Help = "The one it listens to", Content = DropDown() });
        rows.Children.Add(new SettingsRow { Title = "Appearance", Content = ChoiceBar("Windows", "Light", "Dark") });
        rows.Children.Add(new SettingsRow { Title = "Sounds", Help = "When it starts listening, asks or can’t do something", Content = Styled(new CheckBox { IsChecked = true }, "Toggle") });
        rows.Children.Add(new SettingsRow { Title = "Steadiness", Help = "Higher is steadier but slower", Content = new Slider { Width = 180, Maximum = 100, Value = 60 } });
        all.Children.Add(new Card { Title = "Talking", Content = rows });

        var inside = new Stack { Gap = 16 };
        var chips = new Stack { Orientation = Orientation.Horizontal, Gap = 8 };
        foreach (var name in (string[])["Priya", "Rahul", "Bengaluru"]) chips.Children.Add(new RemovableChip { Content = name });
        inside.Children.Add(chips);
        inside.Children.Add(new ProgressBar { Maximum = 100, Value = 50 });
        inside.Children.Add(Styled(new CheckBox { Content = "Stay signed in on this PC", IsChecked = true }, "TickBox"));
        all.Children.Add(new Card { Content = inside });

        Put(sheet, 30, 30, all);
    });

    /// <summary>As drawn, pointer over, pressed, turned off, and the ring of the keyboard focus.</summary>
    public static FrameworkElement OurStates() => Sheet(1640, 500, sheet =>
    {
        string[] states = ["Normal", "Pointer over", "Pressed", "Turned off", "Keyboard focus"];
        for (var i = 0; i < states.Length; i++)
        {
            var column = new Stack { Gap = 16, Width = 136 };
            var title = new TextBlock { Text = states[i] };
            title.SetResourceReference(FrameworkElement.StyleProperty, "Text.Helper");
            column.Children.Add(title);
            var icon = Styled(new RadioButton { Content = "Home", IsChecked = true, GroupName = Guid.NewGuid().ToString() }, "MenuButton");
            icon.SetResourceReference(Ui.IconProperty, "Icon.Home");
            foreach (var control in (Control[])
            [
                Button("Primary", "Button.Primary"), Button("Secondary", "Button.Secondary"), Button("Small", "Button.SecondarySmall"), IconButton("Close", "Icon.CloseOutlined"),
                Styled(new CheckBox { IsChecked = true }, "Toggle"), Styled(new CheckBox { Content = "Tick" }, "TickBox"), icon, DropDown(),
            ])
            {
                column.Children.Add(control);
                Show(control, i);
            }
            Put(sheet, 30 + i * 156, 24, column);
        }

        // A picture has no pointer and no focus, so this sets what the styles' triggers would set.
        static void Show(Control control, int state) => control.Loaded += (_, _) =>
        {
            if (state == 3) control.IsEnabled = false;
            if (state is 1 or 2 && control.Template?.FindName("Over", control) is Border over) over.SetResourceReference(UIElement.OpacityProperty, state == 1 ? "State.Over" : "State.Pressed");
            if (state == 4 && control.FocusVisualStyle is { } ring && AdornerLayer.GetAdornerLayer(control) is { } layer) layer.Add(new Ring(control, ring));
        };
    });

    /// <summary>The focus ring the way WPF draws it: an empty control with the FocusVisualStyle, as large as the control.</summary>
    private sealed class Ring : Adorner
    {
        private readonly Control _ring;

        public Ring(UIElement control, Style style) : base(control)
        {
            _ring = new Control { Style = style };
            AddVisualChild(_ring);
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _ring;

        protected override Size ArrangeOverride(Size size)
        {
            _ring.Arrange(new Rect(size));
            return size;
        }
    }

    private static FrameworkElement Sheet(double width, double height, Action<Canvas> fill)
    {
        var both = new Grid { Width = width, Height = height, UseLayoutRounding = true };
        both.ColumnDefinitions.Add(new ColumnDefinition());
        both.ColumnDefinitions.Add(new ColumnDefinition());
        both.Children.Add(Half(0, ColorSet.Light, SheetLight, new CornerRadius(24, 0, 0, 24)));
        both.Children.Add(Half(1, ColorSet.Dark, SheetDark, new CornerRadius(0, 24, 24, 0)));
        return both;

        Border Half(int column, ColorSet colors, Color behind, CornerRadius corner)
        {
            // Each half has its own colours, whatever the app's theme is.
            var canvas = new Canvas();
            var half = new Border { Background = new SolidColorBrush(behind), CornerRadius = corner, Child = new AdornerDecorator { Child = canvas }, Resources = ThemeManager.Load(colors) };
            Grid.SetColumn(half, column);
            fill(canvas);
            return half;
        }
    }

    private static void Put(Canvas sheet, double left, double top, FrameworkElement control)
    {
        Canvas.SetLeft(control, left);
        Canvas.SetTop(control, top);
        sheet.Children.Add(control);
    }

    private static T Styled<T>(T control, string style) where T : FrameworkElement
    {
        control.SetResourceReference(FrameworkElement.StyleProperty, style);
        return control;
    }

    private static T Hint<T>(T control, string hint) where T : FrameworkElement
    {
        Ui.SetHint(control, hint);
        return control;
    }

    private static T Fill<T>(T control) where T : FrameworkElement
    {
        Stack.SetFill(control, true);
        return control;
    }

    private static Button Button(string words, string style) => Styled(new Button { Content = words }, style);

    private static Button IconButton(string name, string icon)
    {
        var button = Styled(new Button(), "Button.Icon");
        AutomationProperties.SetName(button, name);
        button.SetResourceReference(Ui.IconProperty, icon);
        return button;
    }

    private static ComboBox DropDown() => new() { ItemsSource = new[] { "Default", "Headset" }, SelectedIndex = 0, Width = 132, HorizontalAlignment = HorizontalAlignment.Left };

    private static ItemsControl ChoiceBar(params string[] choices)
    {
        var bar = Styled(new ItemsControl(), "ChoiceBar");
        foreach (var choice in choices) bar.Items.Add(Styled(new RadioButton { Content = choice, IsChecked = choice == choices[0] }, "ChoiceButton"));
        return bar;
    }
}
