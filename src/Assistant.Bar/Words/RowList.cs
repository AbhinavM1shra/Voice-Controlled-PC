using System.Windows;
using System.Windows.Controls;

namespace Assistant.Bar;

/// <summary>
/// A list that only makes the rows that can be seen. Each word of a dictation is a control of its own, and 200 dictations at once took 250 MB
/// (24 Dec 2026).
/// </summary>
internal sealed class RowList : ItemsControl
{
    public RowList()
    {
        Focusable = false;
        var panel = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
        ItemsPanel = new ItemsPanelTemplate(panel);
        var scroll = new FrameworkElementFactory(typeof(ScrollViewer), "Scroll");
        scroll.SetValue(FocusableProperty, false);
        scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        Template = new ControlTemplate(typeof(RowList)) { VisualTree = scroll };
        VirtualizingPanel.SetIsVirtualizing(this, true);
        // By pixels: a row with a long dictation can be higher than the list.
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
    }

    /// <summary>Makes the row for an item.</summary>
    public Func<object, UIElement> Make { get; set; } = _ => new Border();

    public ScrollViewer? Scroll => GetTemplateChild("Scroll") as ScrollViewer;

    protected override DependencyObject GetContainerForItemOverride() => new ContentPresenter();

    protected override bool IsItemItsOwnContainerOverride(object item) => false;

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item) => ((ContentPresenter)element).Content = Make(item);

    // Nothing of what was said stays behind in a row that is gone.
    protected override void ClearContainerForItemOverride(DependencyObject element, object item) => ((ContentPresenter)element).Content = null;
}
