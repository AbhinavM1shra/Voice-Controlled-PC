using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.Dialogs;

/// <summary>A window on top of the main window. Esc closes it.</summary>
internal sealed class DialogWindow : Window
{
    /// <param name="screen">Its file name in design/ui-v8, which gives its size.</param>
    /// <param name="size">Its size when it is not in the design.</param>
    public DialogWindow(string screen, DialogView view, Size? size = null)
    {
        Screen = screen;
        var design = size ?? (ScreenList.Find(screen) is { } found ? new Size(found.Width, found.Height) : throw new ArgumentException($"There is no screen \"{screen}\".", nameof(screen)));
        (Width, Height) = (Math.Min(design.Width, SystemParameters.WorkArea.Width), Math.Min(design.Height, SystemParameters.WorkArea.Height));
        Title = view.WindowTitle;
        ResizeMode = view.HasOnlyClose ? ResizeMode.NoResize : ResizeMode.CanResize;
        if (!view.HasOnlyClose) (MinWidth, MinHeight) = (Math.Min(960, Width), Math.Min(640, Height));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Brush.Surface.Canvas");
        Content = view;
        WindowFrame.Attach(this, view, view.TitleBar);
        InputBindings.Add(new KeyBinding(new RelayCommand(Close), Key.Escape, ModifierKeys.None));
        AutomationProperties.SetIsDialog(this, true);
        Loaded += (_, _) => Keys.GoTo(Keys.First(view.Inside));
    }

    public string Screen { get; }

    /// <summary>Opens a window on top of the one that <paramref name="from"/> is in.</summary>
    public static void Show(DependencyObject from, string screen, DialogView view, Size? size = null)
    {
        var window = new DialogWindow(screen, view, size) { ShowInTaskbar = false };
        if (GetWindow(from) is { } owner) (window.Owner, window.WindowStartupLocation) = (owner, WindowStartupLocation.CenterOwner);
        Windows.ShowOnTop(window);
    }
}
