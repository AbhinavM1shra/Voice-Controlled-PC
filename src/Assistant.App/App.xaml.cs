using System.Windows;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>
/// The WPF application: the theme's resources and the colours in use. It does nothing on start by itself (see
/// <see cref="Startup"/>), so the tests can create it too.
/// </summary>
public partial class App : Application
{
    /// <summary>The colours in use: Windows' own setting, light or dark.</summary>
    public ThemeManager Theme { get; private set; } = null!;

    /// <summary>Loads the resources and the first colours. Call it once, right after the constructor.</summary>
    public void Load(Appearance appearance = Appearance.Windows)
    {
        InitializeComponent();
        Theme = new ThemeManager(Resources) { Appearance = appearance };
    }
}
