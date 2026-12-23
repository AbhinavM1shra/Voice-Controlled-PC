using System.Windows;
using System.Windows.Controls;
using Assistant.Theme;

namespace Assistant.App.Screens;

/// <summary>A plain window around a control sheet, for --screen controls/01-button.</summary>
internal sealed class SheetWindow : Window
{
    public SheetWindow(Screen screen, FrameworkElement sheet)
    {
        Title = $"{AppInfo.Name}: {screen.Name}";
        OurWindow.Style(this);
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = sheet,
        };
    }
}
