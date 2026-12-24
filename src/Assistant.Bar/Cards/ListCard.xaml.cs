using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Assistant.Theme;
using VoicePc.Feedback;

namespace Assistant.Bar;

/// <summary>A list under the bar that stays until it is closed: what can be said, or what was heard. One can go on talking meanwhile.</summary>
public partial class ListCard : UserControl
{
    /// <summary>Everything of the card but the list, with the design's gaps.</summary>
    private const double Around = 24 + 27 + 16 + 24, WithFoot = 16 + 17;

    public ListCard() => InitializeComponent();

    public event Action? CloseAsked;

    /// <summary>The card may be this high; a longer list scrolls.</summary>
    public double Room
    {
        set => Scroll.MaxHeight = Math.Max(120, value - Around - (Foot.Visibility == Visibility.Visible ? WithFoot : 0));
    }

    /// <summary>What works now, as the engine lists it.</summary>
    public void ShowHelp(IReadOnlyList<HelpSection> sections)
    {
        TitleText.Text = "What you can say";
        Foot.Visibility = Visibility.Collapsed;
        Body.Gap = 16;
        Body.Children.Clear();
        foreach (var section in sections)
        {
            var group = new Stack { Gap = 10 };
            var title = Words(section.Title, "Text.Label", "Brush.Text.Secondary");
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
            group.Children.Add(title);
            foreach (var item in section.Items)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = item.Note is null ? new GridLength(1, GridUnitType.Star) : new GridLength(160) });
                if (item.Note is not null) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(Words(item.Phrase, "Text.Label", "Brush.Text.Primary"));
                if (item.Note is { } note)
                {
                    var does = Words(note, "Text.Body", "Brush.Text.Secondary");
                    does.Margin = new Thickness(16, 0, 0, 0);
                    Grid.SetColumn(does, 1);
                    row.Children.Add(does);
                }
                group.Children.Add(row);
            }
            Body.Children.Add(group);
        }
        AutomationProperties.SetName(this, TitleText.Text);
    }

    /// <summary>What was heard, the newest first, and what became of it.</summary>
    public void ShowHeard(IReadOnlyList<HeardLine> lines, string appName)
    {
        TitleText.Text = "What it heard";
        Foot.Text = $"Cleared when you close {appName}.";
        Foot.Visibility = Visibility.Visible;
        Body.Gap = 0;
        Body.Children.Clear();
        if (lines.Count == 0) Body.Children.Add(Words("Nothing yet.", "Text.Body", "Brush.Text.Secondary"));
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var (icon, color, name) = line.Kind switch
            {
                HeardKind.NotCaught => ("Icon.ArrowClockwise", "Brush.Status.Warning", "Not caught"),
                HeardKind.Stopped => ("Icon.CloseOutlined", "Brush.Text.Secondary", "Not done"),
                HeardKind.Failed => ("Icon.ErrorFilled", "Brush.Status.Error", "Didn’t work"),
                _ => ("Icon.CheckCircleFilled", "Brush.Status.Success", "Done"),
            };
            var sign = new Icon { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            sign.SetResourceReference(Icon.DataProperty, icon);
            sign.SetResourceReference(ForegroundProperty, color);
            AutomationProperties.SetName(sign, name);
            var words = new Stack { Gap = 2 };
            words.Children.Add(Words(line.Title, "Text.Label", "Brush.Text.Primary"));
            if (line.Outcome.Length > 0) words.Children.Add(Words(line.Outcome, "Text.Helper", "Brush.Text.Secondary"));
            Stack.SetFill(words, true);
            var row = new Border
            {
                Padding = new Thickness(0, 12, 0, 12), BorderThickness = new Thickness(0, 0, 0, i < lines.Count - 1 ? 1 : 0),
                Child = new Stack { Orientation = Orientation.Horizontal, Gap = 12, Centre = true, Children = { sign, words } },
            };
            row.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
            Body.Children.Add(row);
        }
        AutomationProperties.SetName(this, TitleText.Text);
    }

    private static TextBlock Words(string text, string style, string color)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(StyleProperty, style);
        block.SetResourceReference(TextBlock.ForegroundProperty, color);
        return block;
    }

    private void OnClose(object sender, RoutedEventArgs e) => CloseAsked?.Invoke();
}
