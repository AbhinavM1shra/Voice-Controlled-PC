using System.Windows;
using System.Windows.Controls;

namespace Assistant.App.Dialogs;

/// <summary>
/// Everything inside a window that opens on top of the main window: its title bar, and what is in it. It is not the window
/// itself (see <see cref="DialogWindow"/>), so the pictures and tests can draw it without one.
/// </summary>
public class DialogView : ContentControl
{
    public static readonly DependencyProperty WindowTitleProperty = DependencyProperty.Register(nameof(WindowTitle), typeof(string), typeof(DialogView), new PropertyMetadata(""));

    public static readonly DependencyProperty HasOnlyCloseProperty = DependencyProperty.Register(nameof(HasOnlyClose), typeof(bool), typeof(DialogView), new PropertyMetadata(false));

    // WPF looks for a style by the exact type, so without this the views made from this class would have none.
    public DialogView() => SetResourceReference(StyleProperty, typeof(DialogView));

    /// <summary>The small words in the title bar.</summary>
    public string WindowTitle
    {
        get => (string)GetValue(WindowTitleProperty);
        set => SetValue(WindowTitleProperty, value);
    }

    /// <summary>A small window: it keeps its size, and has no buttons to minimise or maximise it.</summary>
    public bool HasOnlyClose
    {
        get => (bool)GetValue(HasOnlyCloseProperty);
        set => SetValue(HasOnlyCloseProperty, value);
    }

    internal TitleBar TitleBar
    {
        get
        {
            ApplyTemplate();
            return (TitleBar)GetTemplateChild("Bar");
        }
    }

    /// <summary>Closes the window around it. In a picture there is none.</summary>
    protected void Close() => Window.GetWindow(this)?.Close();
}
