using System.Windows;

namespace Assistant.App.Screens;

/// <summary>
/// One picture of the design, by its file name in design/ui-v8 without the ending, such as "settings/04-general".
/// </summary>
/// <param name="Name">The file name.</param>
/// <param name="Width">Width at 100%.</param>
/// <param name="Height">Height at 100%.</param>
/// <param name="Draw">Makes everything inside the window, title bar included; null while the screen is not built.</param>
internal sealed record Screen(string Name, double Width, double Height, Func<FrameworkElement>? Draw)
{
    /// <summary>The control sheets show light and dark next to each other, so there is one picture and not two.</summary>
    public bool IsSheet => Name.StartsWith("controls/", StringComparison.Ordinal);

    public bool IsBuilt => Draw is not null;
}
