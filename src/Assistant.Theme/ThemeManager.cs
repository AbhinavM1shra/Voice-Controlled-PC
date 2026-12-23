using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Assistant.Theme;

/// <summary>What the user picks under "Appearance".</summary>
public enum Appearance
{
    /// <summary>The same as Windows, also when that changes while the app is open.</summary>
    Windows,
    Light,
    Dark,
}

/// <summary>The three Colors files.</summary>
public enum ColorSet
{
    Light,
    Dark,
    HighContrast,
}

/// <summary>
/// Puts the right Colors file into an app's resources and swaps it when the user's choice or Windows changes. Only that
/// one file is swapped, so everything on screen must take its brushes with DynamicResource. High contrast always wins.
/// Use it on the UI thread.
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private readonly ResourceDictionary _resources;
    private readonly Func<bool> _windowsIsDark;
    private readonly Func<bool> _highContrast;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private ResourceDictionary? _colors;
    private Appearance _appearance;
    private bool _following;

    public ThemeManager(ResourceDictionary resources)
        : this(resources, ReadWindowsIsDark, () => SystemParameters.HighContrast)
    {
    }

    /// <summary>For tests: with made-up Windows settings.</summary>
    public ThemeManager(ResourceDictionary resources, Func<bool> windowsIsDark, Func<bool> highContrast)
    {
        _resources = resources;
        _windowsIsDark = windowsIsDark;
        _highContrast = highContrast;
        Refresh();
    }

    /// <summary>The colours on screen now.</summary>
    public ColorSet Current { get; private set; }

    /// <summary>After the colours were swapped.</summary>
    public event EventHandler? Changed;

    public Appearance Appearance
    {
        get => _appearance;
        set
        {
            _appearance = value;
            Refresh();
        }
    }

    /// <summary>Which colours belong to a choice and Windows' settings.</summary>
    public static ColorSet Choose(Appearance appearance, bool windowsIsDark, bool highContrast) => appearance switch
    {
        _ when highContrast => ColorSet.HighContrast,
        Appearance.Light => ColorSet.Light,
        Appearance.Dark => ColorSet.Dark,
        _ => windowsIsDark ? ColorSet.Dark : ColorSet.Light,
    };

    /// <summary>A new copy of one Colors file.</summary>
    public static ResourceDictionary Load(ColorSet set) =>
        new() { Source = new Uri($"pack://application:,,,/Assistant.Theme;component/Colors.{set}.xaml", UriKind.Absolute) };

    /// <summary>Starts reacting to Windows: light or dark, high contrast on or off, another contrast theme.</summary>
    public void FollowWindows()
    {
        if (_following) return;
        _following = true;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>Looks at the settings again and swaps the colours when they differ.</summary>
    public void Refresh()
    {
        var wanted = Choose(_appearance, _windowsIsDark(), _highContrast());
        // High contrast takes the user's own system colours, and those can change while it stays on.
        if (_colors is not null && wanted == Current && wanted != ColorSet.HighContrast) return;

        var colors = Load(wanted);
        var place = _colors is null ? -1 : _resources.MergedDictionaries.IndexOf(_colors);
        if (place >= 0) _resources.MergedDictionaries[place] = colors;
        else _resources.MergedDictionaries.Insert(0, colors);
        _colors = colors;
        Current = wanted;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (!_following) return;
        _following = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    // The event comes from another thread, and WPF reads the new system colours from its own copy of the same message:
    // Background priority lets that happen first.
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle)
            _dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);
    }

    private static bool ReadWindowsIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
}
