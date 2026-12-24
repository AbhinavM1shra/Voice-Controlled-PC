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
        var icons = All<Icon>(view).ToList();
        var chips = All<Chip>(view).ToList();
        var menus = All<ComboBox>(view).ToList();
        var cards = All<Card>(view).ToList();
        var others = All<FrameworkElement>(view).Where(e => e is Slider or ProgressBar or Banner or Avatar or AppTile or SoundBars or BarPicture or Bar.BarView or GestureCard or SayThis or BigKey or NumberLabel or CameraPicture or LockedCard or RemovableChip or StepBar or PasswordField).ToList();
        foreach (var item in items)
        {
            if (item.IsText) CompareText(item);
            // A feature that this PC can't run looks like a card, but it is not a button.
            else if (Starts(item, "Feature / ") && item.Notes.Contains("fill State.OffSubtle")) ComparePlace(item, others);
            else if (item.Control is "Button" or "Toggle" or "Tick box" or "Menu item" or "Choice card" || Starts(item, "Button / ", "Feature / ", "App / ") || item.Name is "Bold" or "Italic" or "List") CompareControl(item);
            else if (item.Control is "Chip") ComparePlace(item, chips);
            // The files say little about a drop-down, only where it is.
            else if (item.Name == "Menu" && item.Rest.StartsWith("the same as", StringComparison.Ordinal)) ComparePlace(item, menus);
            else if (item.Name.StartsWith("Icon.", StringComparison.Ordinal)) CompareIcon(item);
            else if (item.Rest.Contains("corner 24, Shadow.", StringComparison.Ordinal)) ComparePlace(item, cards);
            else if (item.Name is "Slider" or "Download" or "Time left" or "Welcome banner" or "Sound level" or "Say this" or "What it sees" or "Where you are"
                || item is { Name: "Check", Bounds.Height: 8 } || (item.Name == "Talk key" && item.Notes.Contains("corner 16")) || Starts(item, "Name / ") || item.Control is "Status bar" or "Gesture" or "Number label" || (item.Name.EndsWith(" icon", StringComparison.Ordinal) && item.Notes.Any(n => n is "corner 9" or "corner 10")) || item.Notes.Contains("corner 36")) ComparePlace(item, others);
        }
        return wrong;

        static bool Starts(LayoutItem item, params string[] names) => names.Any(n => item.Name.StartsWith(n, StringComparison.Ordinal));

        void CompareText(LayoutItem item)
        {
            // The design shows a password as typed. Ours is empty: nobody fills in a password, so only its box is there.
            if (item.Name.All(c => c == '•'))
            {
                if (!others.OfType<PasswordField>().Any(p => Bounds(p, view).Contains(Middle(item.Bounds)) && !p.HasText)) wrong.Add("there is no empty password box");
                return;
            }
            // Words in a text box are not a TextBlock. The box starts 12 px left of its words.
            if (All<TextBox>(view).FirstOrDefault(b => b.Text == item.Name && Bounds(b, view).Contains(Middle(item.Bounds))) is { } box)
            {
                if (Math.Abs(Bounds(box, view).Left + 12 - item.Bounds.Left) > Close || ((SolidColorBrush)box.Foreground).Color != Colour(item)) wrong.Add($"the box with \"{item.Name}\" is at {Show(Bounds(box, view))}");
                return;
            }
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

            var color = Colour(item);
            if ((ours.Foreground as SolidColorBrush)?.Color != color) wrong.Add($"\"{item.Name}\" has colour {ours.Foreground}, the design has {item.Notes[1]} {color}");
        }

        // The files have the words behind a tick box as a text of their own, so only the box counts here.
        Rect Place(ButtonBase control)
        {
            var all = Bounds(control, view);
            return control is CheckBox { Content: not null } ? new Rect(all.Left, Middle(all).Y - 9, 18, 18) : all;
        }

        Color Colour(LayoutItem item) => item.Notes[item.IsText ? 1 : 0] switch
        {
            "white" => Colors.White,
            ['#', ..] hex => (Color)ColorConverter.ConvertFromString(hex),
            var key => ((SolidColorBrush)colors(item)["Brush." + key]).Color,
        };

        void CompareIcon(LayoutItem item)
        {
            var shape = view.FindResource(item.Name);
            var ours = icons.Where(i => ReferenceEquals(i.Data, shape)).MinBy(i => Far(Bounds(i, view), item.Bounds));
            if (ours is null || Far(Bounds(ours, view), item.Bounds) > Close || Math.Abs(ours.ActualWidth - item.Bounds.Width) > 0.5)
                wrong.Add($"{item.Name} is at {Show(ours is null ? Rect.Empty : Bounds(ours, view))}, the design has {Show(item.Bounds)}");
            else if (((SolidColorBrush)ours.Foreground).Color != Colour(item)) wrong.Add($"{item.Name} at {Show(item.Bounds)} has colour {ours.Foreground}, the design has {item.Notes[0]}");
            if (ours is not null) icons.Remove(ours);
        }

        void ComparePlace<T>(LayoutItem item, List<T> all) where T : FrameworkElement
        {
            var ours = all.MinBy(c => Far(Bounds(c, view), item.Bounds));
            if (ours is null || Far(Bounds(ours, view), item.Bounds) > Close || Math.Abs(ours.ActualWidth - item.Bounds.Width) > Close || Math.Abs(ours.ActualHeight - item.Bounds.Height) > Close)
                wrong.Add($"{item.Name} is at {Show(ours is null ? Rect.Empty : Bounds(ours, view))}, the design has {Show(item.Bounds)}");
            if (ours is not null) all.Remove(ours);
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
            var ours = controls.MinBy(c => Far(Place(c), item.Bounds));
            var at = ours is null ? Rect.Empty : Place(ours);
            // A button is as wide as its words, and those are a little shorter without letter spacing: about 0.2 px a letter.
            var spacing = ours is Button { Content: string words } ? words.Length * 0.2 : 0;
            var across = new[] { at.Left - item.Bounds.Left, at.Right - item.Bounds.Right, Middle(at).X - Middle(item.Bounds).X }.Min(Math.Abs);
            if (ours is null || Math.Abs(at.Top - item.Bounds.Top) > Close || Math.Abs(at.Bottom - item.Bounds.Bottom) > Close
                || across > Close || at.Width - item.Bounds.Width > Close || item.Bounds.Width - at.Width > Math.Max(Close, spacing))
                wrong.Add($"{item.Name} is at {Show(at)}, the design has {Show(item.Bounds)}");
            if (ours is null) return;
            controls.Remove(ours);
            if (item.Name.StartsWith("Button / ", StringComparison.Ordinal) && !Equals(ours.Content, item.Name["Button / ".Length..])) wrong.Add($"{item.Name} says \"{ours.Content}\"");
            var hasState = item.Control is "Choice card" || Starts(item, "Feature / ", "App / ") || item.Name is "Bold" or "Italic" or "List";
            var isSelected = (item.Name + item.Rest).Contains("Selected=Yes", StringComparison.Ordinal) || item.Rest.Contains("border 2 Primary.Base", StringComparison.Ordinal) || item.Rest.Contains("border 3 Primary.Base", StringComparison.Ordinal);
            if (hasState && (ours as ToggleButton)?.IsChecked != isSelected) wrong.Add($"{item.Name} at {Show(item.Bounds)} is {(ours as ToggleButton)?.IsChecked}");
            if (item.Rest.Contains("(On=", StringComparison.Ordinal) && (ours as ToggleButton)?.IsChecked != item.Rest.Contains("(On=Yes", StringComparison.Ordinal)) wrong.Add($"{item.Name} at {Show(item.Bounds)} is {(ours as ToggleButton)?.IsChecked}");
        }
    }

    /// <summary>Our button at the place of a button of the design.</summary>
    public static ButtonBase ButtonAt(FrameworkElement view, LayoutItem item) => All<ButtonBase>(view).MinBy(b => Far(Bounds(b, view), item.Bounds))!;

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
