using System.Windows;
using System.Windows.Media;
using Assistant.App.Pages;

namespace Assistant.App.ViewModels;

/// <summary>
/// One page of the main window: its place in the menu, and the page itself. The page is made when it is first needed and
/// then kept, so what was changed on it stays.
/// </summary>
/// <param name="name">Its name in the menu.</param>
/// <param name="screen">Its file name in design/ui-v8.</param>
/// <param name="icon">Its icon's key in the theme, or null when it has a letter.</param>
/// <param name="make">Makes the page.</param>
internal sealed class PageItem(string name, string screen, string? icon, Func<SettingsPage> make) : Observable
{
    private SettingsPage? _view;
    private bool _isCurrent;

    /// <summary>The menu, a screen reader or a voice command chose this page.</summary>
    public event Action<PageItem>? Chosen;

    public string Name => name;

    /// <summary>The user has another name now.</summary>
    public void Rename(string now)
    {
        name = now;
        Changed("");
    }

    public string Screen => screen;

    public Geometry? Icon => icon is null ? null : (Geometry)Application.Current.FindResource(icon);

    /// <summary>The first letter of the name: the profile has it in a circle, in place of an icon.</summary>
    public string? Letter => icon is null ? name[..1].ToUpperInvariant() : null;

    public SettingsPage View => _view ??= make();

    /// <summary>This is the page the window shows.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (Set(ref _isCurrent, value) && value) Chosen?.Invoke(this);
        }
    }
}

/// <summary>Pages that belong together in the menu.</summary>
/// <param name="Heading">The small words above them; null for the first group.</param>
internal sealed record MenuGroup(string? Heading, IReadOnlyList<PageItem> Pages);
