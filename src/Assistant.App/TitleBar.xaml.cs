using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>Our own title bar. The window around it needs <see cref="WindowFrame"/>, so that dragging and snapping work.</summary>
public partial class TitleBar : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(TitleBar), new PropertyMetadata(AppInfo.Name));

    public static readonly DependencyProperty HasOnlyCloseProperty = DependencyProperty.Register(nameof(HasOnlyClose), typeof(bool), typeof(TitleBar), new PropertyMetadata(false, OnButtonsChanged));

    public static readonly DependencyProperty CanMaximiseProperty = DependencyProperty.Register(nameof(CanMaximise), typeof(bool), typeof(TitleBar), new PropertyMetadata(true, OnButtonsChanged));

    public TitleBar() => InitializeComponent();

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.TitleBar);

    /// <summary>For small windows: no buttons to minimise or maximise.</summary>
    public bool HasOnlyClose
    {
        get => (bool)GetValue(HasOnlyCloseProperty);
        set => SetValue(HasOnlyCloseProperty, value);
    }

    /// <summary>False for a window that keeps its size but can be minimised.</summary>
    public bool CanMaximise
    {
        get => (bool)GetValue(CanMaximiseProperty);
        set => SetValue(CanMaximiseProperty, value);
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

    private static void OnButtonsChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var bar = (TitleBar)o;
        bar.Minimise.Visibility = bar.HasOnlyClose ? Visibility.Collapsed : Visibility.Visible;
        bar.Maximise.Visibility = bar.HasOnlyClose || !bar.CanMaximise ? Visibility.Collapsed : Visibility.Visible;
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
