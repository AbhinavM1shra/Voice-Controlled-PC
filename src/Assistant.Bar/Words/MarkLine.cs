using System.Windows;
using System.Windows.Media;

namespace Assistant.Bar;

/// <summary>The line under a word that it was unsure about: dotted, or solid. It is as wide as the word and asks for no room of its own.</summary>
internal sealed class MarkLine : FrameworkElement
{
    internal const double Thick = 2;

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(MarkLine),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public MarkLine(Unsure unsure)
    {
        IsDotted = unsure != Unsure.Very;
        (Height, VerticalAlignment, IsHitTestVisible) = (Thick, VerticalAlignment.Bottom, false);
        SetResourceReference(StrokeProperty, IsDotted ? "Brush.Status.Warning" : "Brush.Status.Error");
    }

    public bool IsDotted { get; }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Thick);

    protected override void OnRender(DrawingContext drawing)
    {
        if (!IsDotted)
        {
            drawing.DrawRectangle(Stroke, null, new Rect(0, 0, ActualWidth, Thick));
            return;
        }
        for (var x = 0.0; x < ActualWidth; x += 2 * Thick) drawing.DrawRectangle(Stroke, null, new Rect(x, 0, Math.Min(Thick, ActualWidth - x), Thick));
    }
}
