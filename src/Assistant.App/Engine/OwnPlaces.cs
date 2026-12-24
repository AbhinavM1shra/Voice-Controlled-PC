using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>Which copy of the app this is, and where it keeps things, for the windows and the start.</summary>
internal static class OwnPlaces
{
    /// <summary>False: it was built from the repository.</summary>
    public static bool IsInstalled => AppFolders.IsInstalled;

    /// <summary>Call it before anything is read or written. The folder with the user's own files.</summary>
    /// <param name="userFolder">After --user-folder; null: the usual one.</param>
    public static string Use(string? userFolder) => AppFolders.Use(AppInfo.Id, userFolder).Own;
}
