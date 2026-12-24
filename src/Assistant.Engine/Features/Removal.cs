using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Assistant.Voice;

/// <summary>
/// Deletes what an installed copy has kept, when the app is removed (24 Dec 2026). It works from a fixed list of folders in
/// %LOCALAPPDATA%\&lt;ID&gt;Data and refuses everything else; it never goes through a link; and of models it only deletes the files that the app
/// itself has put there. The folder of a copy from the repository, %LOCALAPPDATA%\VoiceAccess, can't be named here at all.
/// </summary>
public sealed partial class Removal
{
    /// <summary>In the folder with all of it, for a moment: the user wants to keep their words and settings.</summary>
    public const string KeepMark = "keep-user.txt";

    /// <summary>A mark that is older is from a removal that never happened.</summary>
    internal static readonly TimeSpan MarkIsGoodFor = TimeSpan.FromMinutes(10);

    // The fixed list. The models have rules of their own, and the user's files can be kept.
    private static readonly string[] Always = [AppFolders.LogsName, AppFolders.CacheName];

    private readonly string _root;
    private readonly IReadOnlyList<FeatureVersion> _versions;

    /// <param name="id">The app's ID.</param>
    /// <param name="local">%LOCALAPPDATA%; the tests have a made-up one.</param>
    /// <param name="versions">The models that the app can have put there; null: <see cref="FeatureList"/>.</param>
    internal Removal(string id, string local, IReadOnlyList<FeatureVersion>? versions = null)
    {
        // An ID with a dot or a slash in it could lead somewhere else.
        if (!GoodId().IsMatch(id)) throw new ArgumentException($"\"{id}\" is not an ID.", nameof(id));
        if (!Path.IsPathFullyQualified(local) || Path.GetPathRoot(local) == Path.GetFullPath(local)) throw new ArgumentException("That is not a folder of the user's.", nameof(local));
        _root = Path.Combine(Path.GetFullPath(local), id + AppFolders.DataEnding);
        _versions = versions ?? FeatureList.All;
    }

    public static Removal OfThisUser(string id) => new(id, AppFolders.Local);

    private string Place(string name) => Path.Combine(_root, name);

    /// <summary>The next <see cref="Delete"/> leaves the user's words and settings.</summary>
    public void KeepUser()
    {
        if (Directory.Exists(_root)) File.WriteAllText(Place(KeepMark), "The app is being removed, and your words and settings stay. This file goes with it.");
    }

    /// <summary>The user has changed their mind, or the removal could not begin.</summary>
    public void ForgetToKeep()
    {
        try
        {
            File.Delete(Place(KeepMark));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is only good for ten minutes.
        }
    }

    /// <summary>Deletes everything of the list. What could not be deleted, or what is not the app's to delete, stays.</summary>
    /// <param name="longest">Then it stops: whoever asks has only so much time.</param>
    /// <returns>The files that are left, of those that should have gone.</returns>
    public IReadOnlyList<string> Delete(TimeSpan longest, DateTime? now = null)
    {
        var left = new List<string>();
        if (!Directory.Exists(_root) || IsLink(_root)) return left;
        var since = Stopwatch.StartNew();
        var mark = new FileInfo(Place(KeepMark));
        var keeps = mark.Exists && (now ?? DateTime.UtcNow) - mark.LastWriteTimeUtc < MarkIsGoodFor;
        var models = Place(AppFolders.ModelsName);
        // The user may have chosen another folder for them; it is written down among their files, so this comes first.
        foreach (var folder in ((string?[])[models, ChosenFolder()]).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)) OurModels(folder);
        // The user's own words before everything else that is only large, and more than once: a file of theirs can be in use for a moment.
        if (!keeps)
        {
            for (var tries = 0; tries < 6 && Directory.Exists(Place(AppFolders.UserName)) && !IsLate(); tries++)
            {
                if (tries > 0) Thread.Sleep(300);
                Tree(Place(AppFolders.UserName));
            }
        }
        foreach (var name in Always) Tree(Place(name));
        left.RemoveAll(path => !File.Exists(path) && !Directory.Exists(path));
        DeleteFile(mark.FullName);
        // Only when nothing is in it any more: a model of the user's own stays where it is.
        DeleteIfEmpty(_root);
        return left;

        bool IsLate() => since.Elapsed > longest;

        void Tree(string folder)
        {
            if (!Directory.Exists(folder)) return;
            // Of a link only the link goes, and never what it leads to.
            if (IsLink(folder))
            {
                Try(folder, () => Directory.Delete(folder));
                return;
            }
            foreach (var entry in Entries(folder))
            {
                if (IsLate())
                {
                    left.Add(entry);
                    return;
                }
                if (Directory.Exists(entry)) Tree(entry);
                else DeleteFile(entry);
            }
            DeleteIfEmpty(folder);
        }

        // Only the files that our downloader has written down as its own, and what it had not finished.
        void OurModels(string folder)
        {
            if (!Directory.Exists(folder) || IsLink(folder)) return;
            foreach (var version in _versions)
            {
                foreach (var name in Downloaded.FilesOf(folder, version) ?? [])
                {
                    var file = Downloaded.Inside(folder, name);
                    if (IsLate()) left.Add(file);
                    else if (!HasLink(folder, file))
                    {
                        DeleteFile(file);
                        for (var above = Path.GetDirectoryName(file)!; above.Length > folder.Length && DeleteIfEmpty(above); above = Path.GetDirectoryName(above)!) { }
                    }
                }
                var unfinished = Path.Combine(folder, Downloader.Unfinished, version.Id);
                if (!HasLink(folder, unfinished)) Tree(unfinished);
                var list = Path.Combine(folder, Downloaded.Folder, version.Id + ".json");
                if (!HasLink(folder, list)) DeleteFile(list);
            }
            DeleteIfEmpty(Path.Combine(folder, Downloader.Unfinished));
            DeleteIfEmpty(Path.Combine(folder, Downloaded.Folder));
            // The folder itself only when it is the app's own.
            if (folder.Equals(models, StringComparison.OrdinalIgnoreCase)) DeleteIfEmpty(folder);
        }

        void DeleteFile(string file) => Try(file, () =>
        {
            if (!File.Exists(file)) return;
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        });

        bool DeleteIfEmpty(string folder)
        {
            if (!Directory.Exists(folder) || IsLink(folder) || Entries(folder).Count > 0) return false;
            Try(folder, () => Directory.Delete(folder));
            return !Directory.Exists(folder);
        }

        void Try(string path, Action delete)
        {
            try
            {
                delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left.Add(path);
            }
        }
    }

    private string? ChosenFolder()
    {
        try
        {
            var file = Path.Combine(Place(AppFolders.UserName), ModelStore.FileName);
            if (!File.Exists(file)) return null;
            using var all = JsonDocument.Parse(File.ReadAllText(file));
            return all.RootElement.TryGetProperty("folder", out var place) && place.ValueKind == JsonValueKind.String && place.GetString() is { Length: > 0 } folder && Path.IsPathFullyQualified(folder) ? Path.GetFullPath(folder) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            return null; // then nothing there is touched
        }
    }

    private static IReadOnlyList<string> Entries(string folder)
    {
        try
        {
            return Directory.GetFileSystemEntries(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false; // it is not there
        }
    }

    /// <summary>Somewhere between the folder and the file there is a link, so the file is really somewhere else.</summary>
    private static bool HasLink(string folder, string file)
    {
        for (var path = file; path is not null && path.Length > folder.Length; path = Path.GetDirectoryName(path)) if (IsLink(path)) return true;
        return false;
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{2,60}$")]
    private static partial Regex GoodId();
}
