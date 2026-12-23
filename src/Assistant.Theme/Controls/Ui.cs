using System.Windows;
using System.Windows.Media;

namespace Assistant.Theme;

/// <summary>
/// Extra words and shapes for the standard WPF controls, so a button or tick box can have the design's look and stay a
/// normal Button or CheckBox for the keyboard and screen readers. The styles in Controls/*.xaml read them.
/// </summary>
public static class Ui
{
    /// <summary>The icon in the control.</summary>
    public static readonly DependencyProperty IconProperty = Attach<Geometry?>("Icon", null);

    /// <summary>The icon's width and height.</summary>
    public static readonly DependencyProperty IconSizeProperty = Attach("IconSize", 20.0);

    /// <summary>One letter in a circle, in place of the icon.</summary>
    public static readonly DependencyProperty BadgeProperty = Attach<string?>("Badge", null);

    /// <summary>How round the control is.</summary>
    public static readonly DependencyProperty CornerProperty = Attach("Corner", default(CornerRadius));

    /// <summary>The grey words in an empty text box.</summary>
    public static readonly DependencyProperty HintProperty = Attach("Hint", "");

    /// <summary>The first line of a choice card.</summary>
    public static readonly DependencyProperty TitleProperty = Attach("Title", "");

    /// <summary>The second line of a choice card.</summary>
    public static readonly DependencyProperty HelpProperty = Attach("Help", "");

    /// <summary>The small words at the right of a choice card, such as a size.</summary>
    public static readonly DependencyProperty NoteProperty = Attach<string?>("Note", null);

    /// <summary>
    /// The pointer is over this window button. Windows itself handles the mouse on the maximise button, for its snap menu,
    /// so WPF doesn't notice the pointer there.
    /// </summary>
    public static readonly DependencyProperty IsHotProperty = Attach("IsHot", false);

    /// <summary>The side menu shows icons only. Everything inside gets it.</summary>
    public static readonly DependencyProperty IsCompactProperty = Inherit("IsCompact", false);

    /// <summary>The title of the settings row around a control. A switch or drop-down has no words of its own, so this is its name.</summary>
    public static readonly DependencyProperty RowTitleProperty = Inherit("RowTitle", "");

    /// <summary>The small text of the settings row around a control: its help text.</summary>
    public static readonly DependencyProperty RowHelpProperty = Inherit("RowHelp", "");

    public static Geometry? GetIcon(DependencyObject o) => (Geometry?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, Geometry? value) => o.SetValue(IconProperty, value);

    public static double GetIconSize(DependencyObject o) => (double)o.GetValue(IconSizeProperty);
    public static void SetIconSize(DependencyObject o, double value) => o.SetValue(IconSizeProperty, value);

    public static string? GetBadge(DependencyObject o) => (string?)o.GetValue(BadgeProperty);
    public static void SetBadge(DependencyObject o, string? value) => o.SetValue(BadgeProperty, value);

    public static CornerRadius GetCorner(DependencyObject o) => (CornerRadius)o.GetValue(CornerProperty);
    public static void SetCorner(DependencyObject o, CornerRadius value) => o.SetValue(CornerProperty, value);

    public static string GetHint(DependencyObject o) => (string)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string value) => o.SetValue(HintProperty, value);

    public static string GetTitle(DependencyObject o) => (string)o.GetValue(TitleProperty);
    public static void SetTitle(DependencyObject o, string value) => o.SetValue(TitleProperty, value);

    public static string GetHelp(DependencyObject o) => (string)o.GetValue(HelpProperty);
    public static void SetHelp(DependencyObject o, string value) => o.SetValue(HelpProperty, value);

    public static string? GetNote(DependencyObject o) => (string?)o.GetValue(NoteProperty);
    public static void SetNote(DependencyObject o, string? value) => o.SetValue(NoteProperty, value);

    public static bool GetIsHot(DependencyObject o) => (bool)o.GetValue(IsHotProperty);
    public static void SetIsHot(DependencyObject o, bool value) => o.SetValue(IsHotProperty, value);

    public static bool GetIsCompact(DependencyObject o) => (bool)o.GetValue(IsCompactProperty);
    public static void SetIsCompact(DependencyObject o, bool value) => o.SetValue(IsCompactProperty, value);

    public static string GetRowTitle(DependencyObject o) => (string)o.GetValue(RowTitleProperty);
    public static void SetRowTitle(DependencyObject o, string value) => o.SetValue(RowTitleProperty, value);

    public static string GetRowHelp(DependencyObject o) => (string)o.GetValue(RowHelpProperty);
    public static void SetRowHelp(DependencyObject o, string value) => o.SetValue(RowHelpProperty, value);

    private static DependencyProperty Attach<T>(string name, T start) =>
        DependencyProperty.RegisterAttached(name, typeof(T), typeof(Ui), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private static DependencyProperty Inherit<T>(string name, T start) =>
        DependencyProperty.RegisterAttached(name, typeof(T), typeof(Ui), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.Inherits));
}
