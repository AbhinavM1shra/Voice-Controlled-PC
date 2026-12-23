using System.Windows;
using System.Windows.Input;
using Assistant.App.Screens;
using Assistant.App.ViewModels;

namespace Assistant.App.Dialogs;

/// <summary>A window on top of the main window. Esc closes it.</summary>
internal sealed class DialogWindow : Window
{
    /// <param name="screen">Its file name in design/ui-v8, which gives its size.</param>
    public DialogWindow(string screen, DialogView view)
    {
        Screen = screen;
        var design = ScreenList.Find(screen)!;
        (Width, Height) = (Math.Min(design.Width, SystemParameters.WorkArea.Width), Math.Min(design.Height, SystemParameters.WorkArea.Height));
        Title = view.WindowTitle;
        ResizeMode = view.HasOnlyClose ? ResizeMode.NoResize : ResizeMode.CanResize;
        if (!view.HasOnlyClose) (MinWidth, MinHeight) = (960, 640);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Brush.Surface.Canvas");
        Content = view;
        WindowFrame.Attach(this, view, view.TitleBar);
        InputBindings.Add(new KeyBinding(new RelayCommand(Close), Key.Escape, ModifierKeys.None));
    }

    public string Screen { get; }

    /// <summary>How a window on top is shown: it waits until it is closed. The tests put something else here.</summary>
    internal static Action<DialogWindow> Open { get; set; } = window => window.ShowDialog();

    /// <summary>Opens a window on top of the one that <paramref name="from"/> is in.</summary>
    public static void Show(DependencyObject from, string screen, DialogView view)
    {
        var window = new DialogWindow(screen, view) { ShowInTaskbar = false };
        if (GetWindow(from) is { } owner) (window.Owner, window.WindowStartupLocation) = (owner, WindowStartupLocation.CenterOwner);
        Open(window);
    }
}
