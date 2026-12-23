using System.Windows;

namespace Assistant.Theme;

/// <summary>The look of the scroll bars and tips in our own windows (OurWindow.xaml), which must not reach the status bar.</summary>
public static class OurWindow
{
    /// <summary>Puts it in a window, or in a view that is drawn without one.</summary>
    public static void Style(FrameworkElement window) =>
        window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Assistant.Theme;component/Controls/OurWindow.xaml", UriKind.Absolute) });
}
