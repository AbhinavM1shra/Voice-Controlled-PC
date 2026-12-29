using Microsoft.Win32;

namespace Assistant.Act.Platform.Windows;

/// <summary>The browser the user has chosen in Windows for web pages.</summary>
public static class DefaultBrowser
{
    private static readonly (string Id, string Name)[] Known =
    [
        ("ChromeHTML", "Google Chrome"), ("MSEdgeHTM", "Microsoft Edge"), ("FirefoxURL", "Firefox"), ("BraveHTML", "Brave"), ("Opera", "Opera"), ("VivaldiHTM", "Vivaldi"),
    ];

    /// <summary>Its name, as "open &lt;name&gt;" has it; null: one that isn't known here.</summary>
    public static string? Name()
    {
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            return NameOf(choice?.GetValue("ProgId") as string);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>"ChromeHTML", "FirefoxURL-308046B0AF4A39CB".</summary>
    public static string? NameOf(string? id) => id is null ? null : Known.FirstOrDefault(k => id.StartsWith(k.Id, StringComparison.OrdinalIgnoreCase)).Name;
}
