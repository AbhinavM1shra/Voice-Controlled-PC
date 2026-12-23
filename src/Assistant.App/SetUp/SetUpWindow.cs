using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.SetUp;

/// <summary>The set-up window. It keeps its size; what is in it is <see cref="SetUpView"/>.</summary>
internal sealed class SetUpWindow : Window
{
    public SetUpWindow(SetUpView view)
    {
        // The design's size, or as much of it as this screen has room for: then the page scrolls.
        (Width, Height) = (Math.Min(960, SystemParameters.WorkArea.Width), Math.Min(760, SystemParameters.WorkArea.Height));
        View = view;
        Title = view.SetUp.Title;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Brush.Surface.Canvas");
        Content = view;
        WindowFrame.Attach(this, view, view.TitleBar);
        if (view.SetUp is RealSetUp real)
        {
            real.Ended += Close;
            Closed += (_, _) => real.Close();
        }
#if DEBUG
        ProblemList.Attach(this, screen => view.Open(screen));
#endif
    }

    public SetUpView View { get; }

    /// <summary>Opens set-up on top of the main window, at one page, with the same settings.</summary>
    public static void Show(DependencyObject from, SetUpView view)
    {
        var window = new SetUpWindow(view);
        if (GetWindow(from) is { } owner) (window.Owner, window.WindowStartupLocation) = (owner, WindowStartupLocation.CenterOwner);
        Windows.ShowOnTop(window);
    }

    /// <summary>"Open home": the end of set-up. The main window is there already, or it opens now.</summary>
    public void GoHome()
    {
        if (Owner is MainWindow main) main.View.Shell.Open(MainView.Home);
        else Windows.Show(new MainWindow(new MainView(MainView.Home, View.SetUp.App)));
        Close();
    }
}
