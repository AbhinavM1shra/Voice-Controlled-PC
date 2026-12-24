using Assistant.App.Engine;

namespace Assistant.App;

/// <summary>The app's names. They are not decided yet, so they are written here and nowhere else.</summary>
public static class AppInfo
{
    /// <summary>
    /// What Windows and the installer know an installed copy by: its folders in %LOCALAPPDATA%, its line in the list of programs that start with
    /// Windows, and its packages. It never changes once people have the app. scripts/make-setup.ps1 reads it here.
    /// </summary>
    public const string Id = "VoiceControlTest";

    /// <summary>The name of an installed copy, for now: it must not be taken for the finished app.</summary>
    public const string InstalledName = "Voice control (test)";

    /// <summary>What the user calls it: "open voice control".</summary>
    public const string SpokenName = "Voice control";

    /// <summary>What it is called in its windows.</summary>
    public static string Name { get; } = OwnPlaces.IsInstalled ? InstalledName : SpokenName;

    /// <summary>The program's own version, as it was built.</summary>
    public static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version is { } version ? version.ToString(3) : "";
}
