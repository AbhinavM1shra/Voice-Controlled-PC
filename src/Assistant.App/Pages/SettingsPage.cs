using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Assistant.Theme;

namespace Assistant.App.Pages;

/// <summary>A page of the main window: its title, and what is on it. It scrolls when it is higher than the window.</summary>
public class SettingsPage : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SettingsPage), new PropertyMetadata(""));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(nameof(Message), typeof(string), typeof(SettingsPage), new PropertyMetadata(""));

    // WPF looks for a style by the exact type, so without this the pages made from this class would have none.
    public SettingsPage() => SetResourceReference(StyleProperty, typeof(SettingsPage));

    // A screen reader says the page's name when the keyboard goes there.
    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Pane);

    /// <summary>The large words at the top; empty on Home, which has a banner.</summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Something to know about the whole page, in a box under its title; usually empty.</summary>
    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }
}
