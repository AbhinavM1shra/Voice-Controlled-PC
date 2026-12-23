using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.Pages;

/// <summary>Permissions: what it may do, and when it asks.</summary>
public partial class PermissionsPage : SettingsPage
{
    private Window? _window;

    public PermissionsPage()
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
        if (IsVisible && DataContext is PermissionsViewModel permissions) _ = permissions.LookAsync();
    }
}
