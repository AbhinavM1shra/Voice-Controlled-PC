using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Assistant.App.Pages;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>
/// What is not connected yet, in the real app: it is there, but turned off, and says so. With pretend data everything can be
/// tried, as in the design.
/// </summary>
internal static class Later
{
    public const string Words = "Coming later";

    /// <summary><c>app:Later.Works="True"</c> on a row: this one is connected, or only says something that is true.</summary>
    public static readonly DependencyProperty WorksProperty = DependencyProperty.RegisterAttached("Works", typeof(bool), typeof(Later));

    /// <summary><c>app:Later.IsOff="True"</c> on a button that doesn't work yet and is not in such a row, or in one that works.</summary>
    public static readonly DependencyProperty IsOffProperty = DependencyProperty.RegisterAttached("IsOff", typeof(bool), typeof(Later));

    /// <summary><c>app:Later.WhyOff="{Binding …}"</c> on a button that is off at times: why, for its tip and for screen readers.</summary>
    public static readonly DependencyProperty WhyOffProperty = DependencyProperty.RegisterAttached("WhyOff", typeof(string), typeof(Later), new PropertyMetadata(null, (o, e) =>
    {
        if (o is Control button) Explain(button, e.NewValue as string);
    }));

    public static string? GetWhyOff(DependencyObject o) => (string?)o.GetValue(WhyOffProperty);
    public static void SetWhyOff(DependencyObject o, string? value) => o.SetValue(WhyOffProperty, value);

    // It has no small text next to it that says so.
    private static void Explain(Control button, string? why)
    {
        button.ToolTip = why;
        ToolTipService.SetShowOnDisabled(button, true);
        AutomationProperties.SetHelpText(button, why is null ? "" : RowOf(button) is { Title.Length: > 0 } of ? $"{of.Title}. {why}" : why);
    }

    /// <summary><c>app:Later.IsHidden="True"</c> on what would show something made up as if it was true.</summary>
    public static readonly DependencyProperty IsHiddenProperty = DependencyProperty.RegisterAttached("IsHidden", typeof(bool), typeof(Later));

    /// <summary><c>app:Later.Help="…"</c> on a row: its small text in the real app, where the design's would not be true.</summary>
    public static readonly DependencyProperty HelpProperty = DependencyProperty.RegisterAttached("Help", typeof(string), typeof(Later));

    /// <summary><c>app:Later.Title="…"</c> on a row: its title in the real app.</summary>
    public static readonly DependencyProperty TitleProperty = DependencyProperty.RegisterAttached("Title", typeof(string), typeof(Later));

    public static string? GetTitle(DependencyObject o) => (string?)o.GetValue(TitleProperty);
    public static void SetTitle(DependencyObject o, string? value) => o.SetValue(TitleProperty, value);

    /// <summary><c>app:Later.IsWide="True"</c> on a drop-down: in the real app its choices are longer than in the design. One that is still too long ends in "…".</summary>
    public static readonly DependencyProperty IsWideProperty = DependencyProperty.RegisterAttached("IsWide", typeof(bool), typeof(Later));

    public static bool GetIsWide(DependencyObject o) => (bool)o.GetValue(IsWideProperty);
    public static void SetIsWide(DependencyObject o, bool value) => o.SetValue(IsWideProperty, value);

    public static string? GetHelp(DependencyObject o) => (string?)o.GetValue(HelpProperty);
    public static void SetHelp(DependencyObject o, string? value) => o.SetValue(HelpProperty, value);

    public static bool GetWorks(DependencyObject o) => (bool)o.GetValue(WorksProperty);
    public static void SetWorks(DependencyObject o, bool value) => o.SetValue(WorksProperty, value);

    public static bool GetIsOff(DependencyObject o) => (bool)o.GetValue(IsOffProperty);
    public static void SetIsOff(DependencyObject o, bool value) => o.SetValue(IsOffProperty, value);

    public static bool GetIsHidden(DependencyObject o) => (bool)o.GetValue(IsHiddenProperty);
    public static void SetIsHidden(DependencyObject o, bool value) => o.SetValue(IsHiddenProperty, value);

    /// <summary>Turns off what is not marked as working. A page's rows are all in its XAML file, so this finds each of them.</summary>
    public static SettingsPage TurnOffTheRest(SettingsPage page)
    {
        foreach (var part in Inside(page).ToList())
        {
            if (GetIsWide(part) && part is ComboBox list)
            {
                list.SetResourceReference(FrameworkElement.WidthProperty, "Size.DropDownWide");
                var text = new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty, new Binding());
                text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                list.ItemTemplate = new DataTemplate { VisualTree = text };
            }
            if (GetTitle(part) is { } title && part is SettingsRow named) named.Title = title;
            if (GetHelp(part) is { } help && part is SettingsRow says) Row.SetHelp(says, help);
            if (GetIsHidden(part) && part is UIElement hidden) hidden.Visibility = Visibility.Collapsed;
            else if (part is SettingsRow row && !GetWorks(row))
            {
                row.Help = Words;
                if (row.Content is UIElement control) control.IsEnabled = false;
                if (row.Lead is UIElement lead) lead.IsEnabled = false; // a tick box in front
                // And it doesn't look as if it was on.
                foreach (var box in ((object?[])[row.Content, row.Lead]).OfType<DependencyObject>().SelectMany(o => Inside(o).Prepend(o)).OfType<CheckBox>())
                {
                    BindingOperations.ClearBinding(box, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty); // to pretend data
                    box.IsChecked = false;
                }
            }
            else if (GetIsOff(part) && part is Control button)
            {
                button.IsEnabled = false;
                Explain(button, Words);
            }
        }
        return page;
    }

    // Two buttons "Remove" are told apart by their rows.
    private static SettingsRow? RowOf(DependencyObject part)
    {
        for (var parent = LogicalTreeHelper.GetParent(part); parent is not null; parent = LogicalTreeHelper.GetParent(parent))
            if (parent is SettingsRow row) return row;
        return null;
    }

    private static IEnumerable<DependencyObject> Inside(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var inside in Inside(child)) yield return inside;
        }
    }
}
