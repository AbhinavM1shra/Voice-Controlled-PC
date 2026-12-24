using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.Theme;

namespace Assistant.Bar;

/// <summary>Asks what a word should be instead: what it could have been, or a box to type in.</summary>
public partial class FixCard : UserControl
{
    private readonly RadioButton _misheard;

    public FixCard(string word, IReadOnlyList<string> suggestions, bool learns)
    {
        InitializeComponent();
        TitleText.Text = $"Change “{word}” to";
        AutomationProperties.SetName(this, TitleText.Text);
        for (var i = 0; i < suggestions.Count; i++) Choices.Children.Add(Suggestion(i + 1, suggestions[i]));
        Choices.Visibility = suggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Why matters only for what it learns.
        Reason.Visibility = learns ? Visibility.Visible : Visibility.Collapsed;
        Foot.Text = suggestions.Count > 0 ? "Click one, or type the right word." : "Click into the box and type the right word.";
        _misheard = Choice("It misheard me");
        Why.Items.Add(_misheard);
        Why.Items.Add(Choice("I changed my mind"));
        _misheard.IsChecked = true;
        Box.PreviewMouseLeftButtonDown += (_, _) => KeyboardAsked?.Invoke();
        // Not with Tab or by itself: only a click gives it the keyboard.
        Box.Focusable = false;

        static RadioButton Choice(string name)
        {
            var button = new RadioButton { Content = name, Focusable = false };
            button.SetResourceReference(StyleProperty, "ChoiceButton");
            return button;
        }
    }

    /// <summary>The word to put there, or null: the word goes. And whether it was misheard.</summary>
    internal event Action<string?, bool>? Decided;

    /// <summary>The user clicked into the box.</summary>
    internal event Action? KeyboardAsked;

    /// <summary>Esc.</summary>
    internal event Action? CloseAsked;

    internal TextBox Field => Box;

    private Button Suggestion(int number, string word)
    {
        var sign = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
        sign.SetResourceReference(Border.BackgroundProperty, "Brush.Tint.Primary");
        var digit = new TextBlock { Text = $"{number}", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        digit.SetResourceReference(StyleProperty, "Text.Number");
        digit.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Primary.OnTonal");
        sign.Child = digit;
        var words = new TextBlock { Text = word, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        words.SetResourceReference(StyleProperty, "Text.Label");
        words.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Primary");
        Stack.SetFill(words, true);
        var button = new Button
        {
            Content = new Stack { Orientation = Orientation.Horizontal, Gap = 10, Centre = true, Children = { sign, words } },
            Focusable = false, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 0, 12, 0),
        };
        button.SetResourceReference(StyleProperty, "Button.Secondary");
        button.SetResourceReference(HeightProperty, "Size.Button");
        Ui.SetCorner(button, new CornerRadius(12));
        AutomationProperties.SetName(button, word);
        button.Click += (_, _) => Decide(word);
        return button;
    }

    private void Decide(string? word) => Decided?.Invoke(word, _misheard.IsChecked == true);

    private void OnTyped(object sender, TextChangedEventArgs e) => ChangeButton.Visibility = Box.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnRemove(object sender, RoutedEventArgs e) => Decide(null);

    private void OnChange(object sender, RoutedEventArgs e)
    {
        if (Box.Text.Trim() is { Length: > 0 } typed) Decide(typed);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) OnChange(sender, e);
        else if (e.Key == System.Windows.Input.Key.Escape) CloseAsked?.Invoke();
        else return;
        e.Handled = true;
    }
}
