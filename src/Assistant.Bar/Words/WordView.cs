using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Assistant.Bar;

/// <summary>A word of a dictation, which can be clicked: dotted yellow under it when it was unsure, solid red when very unsure (design/ui-v8/dictation/02).</summary>
internal sealed class WordView : Button
{
    /// <summary>The gaps of a line in the design.</summary>
    internal const double Gap = 4;

    /// <param name="isOnly">Only for looking at, in the line that explains the marks.</param>
    public WordView(string text, Unsure unsure, bool isChosen = false, bool isOnly = false)
    {
        (Focusable, IsHitTestVisible, SnapsToDevicePixels) = (false, !isOnly, true);
        OverridesDefaultStyle = true;
        Template = Bare;
        if (!isOnly) Cursor = System.Windows.Input.Cursors.Hand;
        var words = new TextBlock { Text = text };
        words.SetResourceReference(StyleProperty, "Text.Body");
        words.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Primary");
        var all = new Grid();
        if (unsure != Unsure.No)
        {
            var very = unsure == Unsure.Very;
            var fill = new Border { CornerRadius = new CornerRadius(4) };
            fill.SetResourceReference(Border.BackgroundProperty, very ? "Brush.Tint.Error" : "Brush.Tint.Warning");
            all.Children.Add(fill);
            all.Children.Add(new MarkLine(unsure));
            words.Margin = new Thickness(2, 0, 2, 0);
        }
        all.Children.Add(words);
        if (isChosen)
        {
            // Around it, and without moving anything: the buttons below are for this one.
            var around = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Margin = new Thickness(-2), IsHitTestVisible = false };
            around.SetResourceReference(Border.BorderBrushProperty, "Brush.Primary.Base");
            all.Children.Add(around);
        }
        Content = all;
        AutomationProperties.SetName(this, unsure switch { Unsure.Very => $"{text}, very unsure", Unsure.Yes => $"{text}, unsure", _ => text });
        if (isOnly) AutomationProperties.SetName(this, text);
        MouseEnter += (_, _) => words.TextDecorations = unsure == Unsure.No ? TextDecorations.Underline : null;
        MouseLeave += (_, _) => words.TextDecorations = null;
    }

    private static readonly ControlTemplate Bare = Make();

    private static ControlTemplate Make()
    {
        // The whole box can be clicked, and not only the letters.
        var box = new FrameworkElementFactory(typeof(Border));
        box.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        box.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = box };
        template.Seal();
        return template;
    }
}
