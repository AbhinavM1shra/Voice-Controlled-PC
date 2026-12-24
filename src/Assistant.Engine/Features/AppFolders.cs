using Assistant.Act.Execution;
using Assistant.Understand.Files;

namespace Assistant.Voice;

/// <summary>
/// Where the app keeps things. A copy that was installed (24 Dec 2026) has all of it in one folder of the user; one that is built from
/// the repository uses its folders "models" and "logs", as the console does. These names are only here.
/// </summary>
public static class AppFolders
{
    /// <summary>In the user's folder: the models that the app has downloaded.</summary>
    public const string ModelsName = "models";

    /// <summary>In the user's folder, too: logs without any words.</summary>
    public const string LogsName = "logs";

    /// <summary>Next to the program: publishing the app puts it there.</summary>
    public const string InstalledMark = "installed.txt";

    /// <summary>The folder with Assistant.slnx above this program; null: this is an installed copy.</summary>
    public static string? Repository { get; } = FindRepository(AppContext.BaseDirectory);

    public static bool IsInstalled => Repository is null;

    /// <summary>The user's own files: %LOCALAPPDATA%\VoiceAccess, or the folder after --user-folder.</summary>
    public static string Own { get; private set; } = UserFile.DefaultFolder;

    /// <summary>Where downloaded models go.</summary>
    public static string Models { get; private set; } = ModelsIn(UserFile.DefaultFolder, Repository, isDefault: true);

    /// <summary>Models that somebody has put there for development; null: an installed copy has no such folder.</summary>
    public static string? DeveloperModels => Repository is null ? null : Path.Combine(Repository, ModelsName);

    /// <summary>Call it first, before the engine and its options are made.</summary>
    public static void Use(string own)
    {
        Own = Path.GetFullPath(own);
        Models = ModelsIn(Own, Repository, isDefault: string.Equals(Own, UserFile.DefaultFolder, StringComparison.OrdinalIgnoreCase));
        ActLog.KeepsNames = false;
        if (IsInstalled) ActLog.Folder = Path.Combine(Own, LogsName);
    }

    /// <summary>With a user folder of its own, a copy from the repository downloads into that one, and leaves the repository's models alone.</summary>
    internal static string ModelsIn(string own, string? repository, bool isDefault) => Path.Combine(repository is not null && isDefault ? repository : own, ModelsName);

    internal static string? FindRepository(string start)
    {
        if (File.Exists(Path.Combine(start, InstalledMark))) return null;
        for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Assistant.slnx"))) return folder.FullName;
        return null;
    }
}
