using System.Windows;
using System.Windows.Controls;

namespace Assistant.Theme;

/// <summary>
/// The columns of a page, next to each other and equally wide. When there is too little room, they go under each other.
/// </summary>
public sealed class Columns : Panel
{
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(Columns), new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty OneColumnBelowProperty = DependencyProperty.Register(
        nameof(OneColumnBelow), typeof(double), typeof(Columns), new FrameworkPropertyMetadata(688.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SideWidthProperty = DependencyProperty.Register(
        nameof(SideWidth), typeof(double), typeof(Columns), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>Narrower than this, everything is in one column.</summary>
    public double OneColumnBelow
    {
        get => (double)GetValue(OneColumnBelowProperty);
        set => SetValue(OneColumnBelowProperty, value);
    }

    /// <summary>The width of the last column when it is not as wide as the others.</summary>
    public double SideWidth
    {
        get => (double)GetValue(SideWidthProperty);
        set => SetValue(SideWidthProperty, value);
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren) child.Measure(new Size(WidthOf(child, available.Width), double.PositiveInfinity));
        var heights = InternalChildren.Cast<UIElement>().Select(c => c.DesiredSize.Height).ToList();
        var height = heights.Count == 0 ? 0 : IsOne(available.Width) ? heights.Sum() + Gap * (heights.Count(h => h > 0) - 1) : heights.Max();
        return new Size(available.Width, Math.Max(0, height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double at = 0;
        foreach (UIElement child in InternalChildren)
        {
            var width = WidthOf(child, final.Width);
            var height = child.DesiredSize.Height;
            child.Arrange(IsOne(final.Width) ? new Rect(0, at, width, height) : new Rect(at, 0, width, height));
            // An empty column must not leave a gap when they are under each other.
            at += IsOne(final.Width) ? (height > 0 ? height + Gap : 0) : width + Gap;
        }
        return final;
    }

    private bool IsOne(double width) => width < OneColumnBelow || InternalChildren.Count < 2;

    private double WidthOf(UIElement child, double width)
    {
        if (IsOne(width)) return width;
        var all = width - Gap * (InternalChildren.Count - 1);
        if (double.IsNaN(SideWidth)) return all / InternalChildren.Count;
        return child == InternalChildren[^1] ? SideWidth : (all - SideWidth) / (InternalChildren.Count - 1);
    }
}

/// <summary>One column of a page: cards under each other.</summary>
public sealed class Column : Stack
{
    static Column() => GapProperty.OverrideMetadata(typeof(Column), new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
}
