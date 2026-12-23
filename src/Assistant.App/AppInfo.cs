namespace Assistant.App;

/// <summary>The app's name. It is not decided yet, so it is written here and nowhere else.</summary>
public static class AppInfo
{
    public const string Name = "Voice control";

    /// <summary>The program's own version, as it was built.</summary>
    public static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version is { } version ? version.ToString(3) : "";
}
