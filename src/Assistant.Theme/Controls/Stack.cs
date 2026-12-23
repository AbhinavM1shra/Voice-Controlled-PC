using System.Windows;
using System.Windows.Controls;

namespace Assistant.Theme;

/// <summary>
/// The design's "row" and "column": children one after another with the same gap between them. A child with
/// <c>Stack.Fill="True"</c> takes the space the others leave ("fills width" in the layout files); two of them share it.
/// </summary>
public class Stack : Panel
{
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(Stack),
        new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(Stack),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty CentreProperty = DependencyProperty.Register(
        nameof(Centre), typeof(bool), typeof(Stack),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty FillProperty = DependencyProperty.RegisterAttached(
        "Fill", typeof(bool), typeof(Stack),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>Puts lower children in the middle of the row, in place of making all equally high ("centred across").</summary>
    public bool Centre
    {
        get => (bool)GetValue(CentreProperty);
        set => SetValue(CentreProperty, value);
    }

    public static bool GetFill(DependencyObject o) => (bool)o.GetValue(FillProperty);
    public static void SetFill(DependencyObject o, bool value) => o.SetValue(FillProperty, value);

    protected override bool HasLogicalOrientation => true;

    protected override Orientation LogicalOrientation => Orientation;

    protected override Size MeasureOverride(Size available)
    {
        var shown = Shown();
        var across = Across(available);
        var left = Along(available) - Gaps(shown.Count);
        double used = 0, widest = 0;

        // First the children with their own size, then the filling ones share what is left.
        foreach (var child in shown.Where(c => !GetFill(c))) Measure(child, Math.Max(0, left - used));
        var filling = shown.Count(GetFill);
        var share = filling == 0 ? 0 : Math.Max(0, left - used) / filling;
        foreach (var child in shown.Where(GetFill)) Measure(child, share);

        return Make(used + Gaps(shown.Count), widest);

        void Measure(UIElement child, double along)
        {
            child.Measure(Make(along, across));
            used += Along(child.DesiredSize);
            widest = Math.Max(widest, Across(child.DesiredSize));
        }
    }

    protected override Size ArrangeOverride(Size final)
    {
        var shown = Shown();
        var filling = shown.Count(GetFill);
        var left = Along(final) - Gaps(shown.Count) - shown.Where(c => !GetFill(c)).Sum(c => Along(c.DesiredSize));
        var share = filling == 0 ? 0 : Math.Max(0, left) / filling;
        double at = 0;
        foreach (var child in shown)
        {
            var along = GetFill(child) ? share : Along(child.DesiredSize);
            var across = Centre ? Math.Min(Across(child.DesiredSize), Across(final)) : Across(final);
            var side = (Across(final) - across) / 2;
            child.Arrange(new Rect(Orientation == Orientation.Vertical ? new Point(side, at) : new Point(at, side), Make(along, across)));
            at += along + Gap;
        }
        return final;
    }

    private List<UIElement> Shown() => [.. InternalChildren.Cast<UIElement>().Where(c => c is not null && c.Visibility != Visibility.Collapsed)];

    private double Gaps(int count) => Math.Max(0, count - 1) * Gap;

    private double Along(Size s) => Orientation == Orientation.Vertical ? s.Height : s.Width;

    private double Across(Size s) => Orientation == Orientation.Vertical ? s.Width : s.Height;

    private Size Make(double along, double across) => Orientation == Orientation.Vertical ? new Size(across, along) : new Size(along, across);
}

/// <summary>What is at the right of a settings row when it is more than one thing: next to each other, in the middle.</summary>
public sealed class Controls : Stack
{
    static Controls()
    {
        OrientationProperty.OverrideMetadata(typeof(Controls), new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.AffectsMeasure));
        GapProperty.OverrideMetadata(typeof(Controls), new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
        CentreProperty.OverrideMetadata(typeof(Controls), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsArrange));
    }
}

/// <summary>Large buttons next to each other.</summary>
public sealed class Buttons : Stack
{
    static Buttons()
    {
        OrientationProperty.OverrideMetadata(typeof(Buttons), new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.AffectsMeasure));
        GapProperty.OverrideMetadata(typeof(Buttons), new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    }
}

/// <summary>
/// The rows in a card: a thin line under every row but the last one shown. It also works as the panel of a list, so the
/// line moves when a row is added or removed.
/// </summary>
public sealed class RowList : Stack
{
    /// <summary>This row has a line under it. The row inside a list's container inherits it.</summary>
    public static readonly DependencyProperty HasLineProperty = DependencyProperty.RegisterAttached(
        "HasLine", typeof(bool), typeof(RowList), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetHasLine(DependencyObject o) => (bool)o.GetValue(HasLineProperty);
    public static void SetHasLine(DependencyObject o, bool value) => o.SetValue(HasLineProperty, value);

    protected override Size MeasureOverride(Size available)
    {
        UIElement? last = null;
        foreach (UIElement child in InternalChildren)
            if (child.Visibility != Visibility.Collapsed) last = child;
        foreach (UIElement child in InternalChildren) SetHasLine(child, child != last);
        return base.MeasureOverride(available);
    }
}
