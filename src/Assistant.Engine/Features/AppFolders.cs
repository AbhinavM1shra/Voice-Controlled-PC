using Assistant.Act.Execution;
using Assistant.Understand.Files;

namespace Assistant.Voice;

/// <summary>Where one copy of the app keeps things.</summary>
/// <param name="Own">The user's own files: settings, words, profile, activity.</param>
/// <param name="Models">Where downloaded models go.</param>
/// <param name="Logs">Logs without any words; null: the repository's, as the console has them.</param>
/// <param name="Cache">What OpenVINO makes of the models. It is made again when it is deleted.</param>
/// <param name="CacheIsShared">A cache that is next to the models already is used on, as the console made it. An installed copy only writes in its own folder.</param>
public sealed record FolderPlan(string Own, string Models, string? Logs, string Cache, bool CacheIsShared);

/// <summary>
/// Where the app keeps things. An installed copy has folders of its own (24 Dec 2026), named after the app's ID, so that it never
/// touches the files of a copy that is built from the repository: that one uses %LOCALAPPDATA%\VoiceAccess and the repository's folders
/// "models" and "logs", as the console does. These names are only here.
/// </summary>
public static class AppFolders
{
    /// <summary>In a folder of the app: the models that it has downloaded.</summary>
    public const string ModelsName = "models";

    /// <summary>Logs without any words.</summary>
    public const string LogsName = "logs";

    public const string CacheName = "cache";

    /// <summary>The settings, words and other files of the user, in the folder of an installed copy.</summary>
    public const string UserName = "user";

    /// <summary>After the app's ID: the folder for all that an installed copy keeps. The folder with the ID alone belongs to the installer, which replaces and removes it.</summary>
    public const string DataEnding = "Data";

    /// <summary>Next to the program: publishing the app puts it there.</summary>
    public const string InstalledMark = "installed.txt";

    /// <summary>The folder with Assistant.slnx above this program; null: this is an installed copy.</summary>
    public static string? Repository { get; } = FindRepository(AppContext.BaseDirectory);

    public static bool IsInstalled => Repository is null;

    /// <summary>What <see cref="Use"/> has chosen. Asking before that is a mistake: it would be the folder of another copy.</summary>
    public static FolderPlan Now => _now ?? throw new InvalidOperationException("AppFolders.Use comes first.");

    private static FolderPlan? _now;

    /// <summary>Models that somebody has put there for development; null: an installed copy has no such folder.</summary>
    public static string? DeveloperModels => Repository is null ? null : Path.Combine(Repository, ModelsName);

    /// <summary>Small models that came with the program itself; null: there are none.</summary>
    public static string? ModelsOfTheProgram => Path.Combine(AppContext.BaseDirectory, ModelsName) is var folder && Directory.Exists(folder) ? folder : null;

    /// <summary>Call it first, before the settings are read and the engine and its options are made.</summary>
    /// <param name="id">The app's ID.</param>
    /// <param name="userFolder">The folder after --user-folder, which then has everything; null: the usual ones.</param>
    public static FolderPlan Use(string id, string? userFolder)
    {
        _now = Of(id, userFolder, Repository, Local);
        ActLog.KeepsNames = false;
        if (_now.Logs is { } logs) ActLog.Folder = logs;
        // Whoever asks for the usual folder must not get the one of a copy from the repository.
        if (IsInstalled) UserFile.DefaultFolder = _now.Own;
        return _now;
    }

    /// <summary>%LOCALAPPDATA%.</summary>
    public static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>The folder with all that an installed copy keeps.</summary>
    public static string DataOf(string id) => DataOf(id, Local);

    internal static string DataOf(string id, string local) => Path.Combine(local, id + DataEnding);

    /// <param name="repository">Of a copy that is built from it; null: an installed copy.</param>
    /// <param name="local">%LOCALAPPDATA%.</param>
    internal static FolderPlan Of(string id, string? userFolder, string? repository, string local)
    {
        if (userFolder is not null) userFolder = Path.GetFullPath(userFolder);
        if (repository is null)
        {
            var all = userFolder ?? DataOf(id, local);
            return new FolderPlan(userFolder ?? Path.Combine(all, UserName), Path.Combine(all, ModelsName), Path.Combine(all, LogsName), Path.Combine(all, CacheName), CacheIsShared: false);
        }
        var usual = Path.Combine(local, UserFile.RepositoryFolderName);
        var own = userFolder ?? usual;
        // With a user folder of its own, a copy from the repository downloads into that one, and leaves the repository's models alone.
        var isUsual = string.Equals(own, usual, StringComparison.OrdinalIgnoreCase);
        return new FolderPlan(own, Path.Combine(isUsual ? repository : own, ModelsName), null, Path.Combine(own, CacheName), CacheIsShared: true);
    }

    internal static string? FindRepository(string start)
    {
        if (File.Exists(Path.Combine(start, InstalledMark))) return null;
        for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Assistant.slnx"))) return folder.FullName;
        return null;
    }
}
