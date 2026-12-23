using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>Compares what we draw with a layout file: every text and every control, its place, font and colour.</summary>
internal static class Look
{
    /// <summary>How far something may be from its place in the design.</summary>
    private const double Close = 4;

    /// <summary>What differs from the design, one line for each thing. Empty is good.</summary>
    /// <param name="view">Our screen, laid out.</param>
    /// <param name="items">The part of the layout file to compare with.</param>
    /// <param name="colors">The Colors file that belongs to an item.</param>
    public static List<string> Differences(FrameworkElement view, IEnumerable<LayoutItem> items, Func<LayoutItem, ResourceDictionary> colors)
    {
        var wrong = new List<string>();
        var texts = All<TextBlock>(view).Where(t => t.Text.Length > 0).ToList();
        var controls = All<ButtonBase>(view).ToList();
        foreach (var item in items)
        {
            if (item.IsText) CompareText(item);
            else if (item.Control is "Button" or "Toggle" or "Tick box" or "Menu item" or "Choice card") CompareControl(item);
        }
        return wrong;

        void CompareText(LayoutItem item)
        {
            var same = texts.Where(t => t.Text == item.Name).ToList();
            if (same.Count == 0)
            {
                wrong.Add($"missing text \"{item.Name}\"");
                return;
            }
            var ours = same.MinBy(t => Across(t, item) + Math.Abs(Middle(Bounds(t, view)).Y - Middle(item.Bounds).Y))!;
            texts.Remove(ours);
            var at = Words(ours, view);
            var across = Across(ours, item);
            var down = Math.Abs(Middle(at).Y - Middle(item.Bounds).Y);
            if (across > Close || down > Close) wrong.Add($"\"{item.Name}\" is at {Show(at)}, the design has {Show(item.Bounds)}");

            var style = (Style)view.FindResource(item.Notes[0]);
            var font = new TextBlock { Style = style };
            if (ours.FontSize != font.FontSize || ours.FontWeight != font.FontWeight || ours.FontFamily.Source != font.FontFamily.Source)
                wrong.Add($"\"{item.Name}\" is {ours.FontSize} {ours.FontWeight}, the design has {item.Notes[0]}");

            var color = item.Notes[1] switch
            {
                "white" => Colors.White,
                ['#', ..] hex => (Color)ColorConverter.ConvertFromString(hex),
                var key => ((SolidColorBrush)colors(item)["Brush." + key]).Color,
            };
            if ((ours.Foreground as SolidColorBrush)?.Color != color) wrong.Add($"\"{item.Name}\" has colour {ours.Foreground}, the design has {item.Notes[1]} {color}");
        }

        // How far the words are from their place, from left to right. Where they start (or their middle, when centred) has to
        // fit. Words that are only as wide as they need may also hang on their right side: ours are a little shorter, because
        // WPF has no letter spacing.
        double Across(TextBlock text, LayoutItem item)
        {
            var at = Words(text, view);
            double left = at.Left - item.Bounds.Left, middle = Middle(at).X - Middle(item.Bounds).X, right = at.Right - item.Bounds.Right;
            return item.Notes.Contains("center") ? Math.Abs(middle)
                : item.Notes.Contains("fills width") ? Math.Abs(left)
                : new[] { left, middle, right }.Min(Math.Abs);
        }

        void CompareControl(LayoutItem item)
        {
            var ours = controls.MinBy(c => Far(Bounds(c, view), item.Bounds));
            var at = ours is null ? Rect.Empty : Bounds(ours, view);
            if (ours is null || Math.Abs(at.Top - item.Bounds.Top) > Close || Math.Abs(at.Bottom - item.Bounds.Bottom) > Close
                || Math.Min(Math.Abs(at.Left - item.Bounds.Left), Math.Abs(at.Right - item.Bounds.Right)) > Close || Math.Abs(at.Width - item.Bounds.Width) > Close)
                wrong.Add($"{item.Name} is at {Show(at)}, the design has {Show(item.Bounds)}");
            if (ours is not null) controls.Remove(ours);
        }
    }

    /// <summary>Every visible element of a type inside a view.</summary>
    public static IEnumerable<T> All<T>(DependencyObject root) where T : UIElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            if (child is T found) yield return found;
            foreach (var inside in All<T>(child)) yield return inside;
        }
    }

    public static Rect Bounds(FrameworkElement element, Visual view) => element.TransformToAncestor(view).TransformBounds(new Rect(element.RenderSize));

    /// <summary>The place of the words themselves: a text block can be much wider than its words.</summary>
    private static Rect Words(TextBlock text, Visual view)
    {
        var box = Bounds(text, view);
        var width = Math.Min(box.Width, text.DesiredSize.Width - text.Margin.Left - text.Margin.Right);
        var left = text.TextAlignment switch
        {
            TextAlignment.Center => box.Left + (box.Width - width) / 2,
            TextAlignment.Right => box.Right - width,
            _ => box.Left,
        };
        return new Rect(left, box.Top, width, box.Height);
    }

    private static Point Middle(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private static double Far(Rect a, Rect b) => (Middle(a) - Middle(b)).Length;

    private static string Show(Rect r) => r.IsEmpty ? "nowhere" : FormattableString.Invariant($"[{r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#}]");
}

/// <summary>Collects what WPF only writes to the debugger: bindings that don't work and resources that are missing.</summary>
internal sealed class WpfErrors : TraceListener
{
    private readonly List<string> _errors = [];

    private static readonly TraceSource[] Sources = [PresentationTraceSources.DataBindingSource, PresentationTraceSources.ResourceDictionarySource, PresentationTraceSources.MarkupSource];

    public WpfErrors()
    {
        PresentationTraceSources.Refresh();
        foreach (var source in Sources)
        {
            source.Switch.Level = SourceLevels.Warning;
            source.Listeners.Add(this);
        }
    }

    public void AssertNone() => Assert.True(_errors.Count == 0, string.Join(Environment.NewLine, _errors.Distinct().Take(5)));

    public override void Write(string? message) { }

    public override void WriteLine(string? message) => _errors.Add(message ?? "");

    protected override void Dispose(bool disposing)
    {
        foreach (var source in Sources) source.Listeners.Remove(this);
        base.Dispose(disposing);
    }
}
