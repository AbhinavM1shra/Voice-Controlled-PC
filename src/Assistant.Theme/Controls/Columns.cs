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

    /// <summary>Narrower than this, everything is in one column. 688 is what a window of 1000 px leaves for the page.</summary>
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

/// <summary>Cards that are all equally large, two next to each other.</summary>
public sealed class Tiles : Panel
{
    private const int Across = 2;
    private const double Gap = 12, RowGap = 20;

    protected override Size MeasureOverride(Size available)
    {
        var width = WidthOfOne(available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(width, double.PositiveInfinity));
        var rows = (InternalChildren.Count + Across - 1) / Across;
        return new Size(available.Width, Math.Max(0, rows * HeightOfOne() + (rows - 1) * RowGap));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (width, height) = (WidthOfOne(final.Width), HeightOfOne());
        for (var i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(new Rect(i % Across * (width + Gap), i / Across * (height + RowGap), width, height));
        return final;
    }

    private static double WidthOfOne(double width) => (width - Gap * (Across - 1)) / Across;

    private double HeightOfOne() => InternalChildren.Count == 0 ? 0 : InternalChildren.Cast<UIElement>().Max(c => c.DesiredSize.Height);
}

/// <summary>Chips next to each other, and on the next line when a line is full.</summary>
public sealed class Flow : Panel
{
    private const double Gap = 8;

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren) child.Measure(available);
        return Place(available.Width, null);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Place(final.Width, (child, at) => child.Arrange(new Rect(at, child.DesiredSize)));
        return final;
    }

    private Size Place(double width, Action<UIElement, Point>? put)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (UIElement child in InternalChildren)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width) (x, y, line) = (0, y + line + Gap, 0);
            put?.Invoke(child, new Point(x, y));
            widest = Math.Max(widest, x + size.Width);
            line = Math.Max(line, size.Height);
            x += size.Width + Gap;
        }
        return new Size(widest, y + line);
    }
}

/// <summary>Cards in three columns, row by row. Each keeps its own height, and a row is as high as its highest.</summary>
public sealed class CardGrid : Panel
{
    private const int Columns = 3;
    private const double Across = 16, Down = 20;

    protected override Size MeasureOverride(Size available)
    {
        var width = Width(available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(width, double.PositiveInfinity));
        var heights = Heights();
        return new Size(double.IsInfinity(available.Width) ? Columns * width + (Columns - 1) * Across : available.Width, heights.Sum() + Math.Max(0, heights.Count - 1) * Down);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (width, heights, top) = (Width(final.Width), Heights(), 0.0);
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            if (i > 0 && i % Columns == 0) top += heights[i / Columns - 1] + Down;
            InternalChildren[i].Arrange(new Rect(i % Columns * (width + Across), top, width, InternalChildren[i].DesiredSize.Height));
        }
        return final;
    }

    private new static double Width(double all) => double.IsInfinity(all) ? 320 : Math.Max(0, (all - (Columns - 1) * Across) / Columns);

    private List<double> Heights() => [.. InternalChildren.Cast<UIElement>().Chunk(Columns).Select(row => row.Max(c => c.DesiredSize.Height))];
}
