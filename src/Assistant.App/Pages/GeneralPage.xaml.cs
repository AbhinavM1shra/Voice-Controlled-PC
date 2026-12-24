using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.Pages;

/// <summary>General: talking to it, and the app itself.</summary>
public partial class GeneralPage : SettingsPage
{
    private Window? _window;

    public GeneralPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Look();
        Loaded += (_, _) =>
        {
            if (_window is not null || Window.GetWindow(this) is not { } window) return;
            _window = window;
            // Back from Windows Settings, where it may have been changed.
            window.Activated += (_, _) => Look();
        };
    }

    private void Look()
    {
        if (IsVisible && DataContext is GeneralViewModel { StartWithWindows: StartUpSwitch start }) start.Look();
    }
}
