using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>Our own title bar. The window around it needs <see cref="WindowFrame"/>, so that dragging and snapping work.</summary>
public partial class TitleBar : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(TitleBar), new PropertyMetadata(AppInfo.Name));

    public static readonly DependencyProperty HasOnlyCloseProperty = DependencyProperty.Register(nameof(HasOnlyClose), typeof(bool), typeof(TitleBar), new PropertyMetadata(false, (o, e) =>
    {
        var bar = (TitleBar)o;
        bar.Minimise.Visibility = bar.Maximise.Visibility = (bool)e.NewValue ? Visibility.Collapsed : Visibility.Visible;
    }));

    public TitleBar() => InitializeComponent();

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>For small windows: no buttons to minimise or maximise.</summary>
    public bool HasOnlyClose
    {
        get => (bool)GetValue(HasOnlyCloseProperty);
        set => SetValue(HasOnlyCloseProperty, value);
    }

    /// <summary>Windows shows its snap menu over this button.</summary>
    internal Button MaximiseButton => Maximise;

    /// <summary>Makes the button say what it will do: maximise, or go back.</summary>
    internal void ShowState(WindowState state)
    {
        var isMaximised = state == WindowState.Maximized;
        Maximise.SetResourceReference(Ui.IconProperty, isMaximised ? "Icon.Restore" : "Icon.Maximise");
        AutomationProperties.SetName(Maximise, isMaximised ? "Restore" : "Maximise");
    }

    // There is no window while the pictures are drawn, and nobody clicks then.
    private void OnMinimise(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(Window.GetWindow(this)!);

    private void OnMaximise(object sender, RoutedEventArgs e)
    {
        var window = Window.GetWindow(this)!;
        if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
        else SystemCommands.MaximizeWindow(window);
    }

    private void OnClose(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(Window.GetWindow(this)!);
}
