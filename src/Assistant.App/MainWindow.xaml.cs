using System.Windows;
using System.Windows.Input;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;

namespace Assistant.App;

/// <summary>The main window. What is in it is <see cref="MainView"/>.</summary>
public partial class MainWindow : Window
{
    public MainWindow(MainView view)
    {
        InitializeComponent();
        View = view;
        // The design's size, or as much of it as this screen has room for (a small laptop at 150%).
        (Width, Height) = (Math.Min(1280, SystemParameters.WorkArea.Width), Math.Min(800, SystemParameters.WorkArea.Height));
        Content = view;
        WindowFrame.Attach(this, view, view.TitleBar);
        InputBindings.Add(new KeyBinding(new RelayCommand(view.GoToSearch), Key.F, ModifierKeys.Control));
#if DEBUG
        ProblemList.Attach(this, screen => SetUpWindow.Show(this, screen, view.Shell.App));
#endif
    }

    public MainView View { get; }
}
