using System.Text.Json;
using Assistant.Understand.Files;

namespace Assistant.Voice;

/// <summary>One version of a feature on this PC.</summary>
/// <param name="IsHere">Its files are here.</param>
/// <param name="IsOurs">The app's own downloader has put them there, so it can remove and move them. Else somebody has added them by hand.</param>
/// <param name="Bytes">How much they take; null: not here.</param>
/// <param name="Download">How getting it is going; null: it was not begun.</param>
/// <param name="IsPartOfProgram">It came with the program, and goes with it.</param>
public sealed record VersionNow(bool IsHere, bool IsOurs, long? Bytes, DownloadNow? Download, bool IsPartOfProgram = false);

/// <summary>
/// The models of the app on this PC: finds them, gets them, and removes or moves those that it has got itself. A download that was
/// running when the program ended goes on at the next start; one that the user has paused doesn't.
/// </summary>
public sealed class ModelStore : IAsyncDisposable
{
    /// <summary>In the user's folder: where the models are, when they were moved.</summary>
    public const string FileName = "models.json";

    private const string PausedMark = ".paused";

    private readonly Func<FeatureVersion, Uri?> _from;
    private readonly DownloadHelp _help;
    private readonly string _first;
    private readonly IReadOnlyList<string> _others;
    private readonly string? _languageModels, _server, _partOfProgram;
    private readonly UserFile? _file;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Downloader> _downloads = [];
    private string? _moved;

    /// <param name="folder">Where downloads go, until the user moves them.</param>
    /// <param name="own">The user's folder, for <see cref="FileName"/>; null: it is not remembered.</param>
    /// <param name="others">Other folders that may have models.</param>
    /// <param name="from">Where a version is downloaded from; null: nowhere yet.</param>
    /// <param name="languageModels">As with <see cref="PartsOnDisk"/>; so is <paramref name="server"/>.</param>
    /// <param name="versions">What there is to have; null: <see cref="FeatureList"/>.</param>
    /// <param name="partOfProgram">One of <paramref name="others"/>: the folder with the models that came with the program.</param>
    public ModelStore(string folder, string? own = null, IReadOnlyList<string>? others = null, Func<FeatureVersion, Uri?>? from = null, DownloadHelp? help = null, string? languageModels = null, string? server = null, IReadOnlyList<FeatureVersion>? versions = null, string? partOfProgram = null)
    {
        _partOfProgram = partOfProgram;
        All = versions ?? FeatureList.All;
        (_first, _others, _from, _help, _languageModels, _server) = (Path.GetFullPath(folder), others ?? [], from ?? DownloadPlace.Of, help ?? new DownloadHelp(), languageModels, server);
        if (own is null) return;
        _file = new UserFile(Path.Combine(own, FileName));
        try
        {
            if (_file.Read() is not { } text) return;
            using var all = JsonDocument.Parse(text);
            _moved = all.RootElement.TryGetProperty("folder", out var place) && place.GetString() is { Length: > 0 } moved && Path.IsPathFullyQualified(moved) ? moved : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _file.SetAside();
        }
    }

    /// <summary>All versions that there are, the best one of a part first.</summary>
    public IReadOnlyList<FeatureVersion> All { get; }

    /// <summary>Something was got, removed or moved, or a download goes on. Raised on any thread, several times a second while one runs.</summary>
    public event Action? Changed;

    /// <summary>Other files are used from now on, so the engine has to start again. Raised on any thread.</summary>
    public event Action? FilesChanged;

    /// <summary>Where downloads go now.</summary>
    public string Folder
    {
        get
        {
            lock (_gate) return _moved ?? _first;
        }
    }

    /// <summary>All folders that can have models, the one with our own first.</summary>
    public IReadOnlyList<string> Folders => [.. ((string[])[Folder, _first, .. _others]).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>What is on this PC now.</summary>
    public PartsOnDisk Disk => new(Folders, _languageModels, _server);

    public bool CanDownload(FeatureVersion version) => _from(version) is not null;

    /// <summary>It reads folders, so not on a window's thread.</summary>
    public VersionNow Of(FeatureVersion version)
    {
        Downloader? download;
        lock (_gate) download = _downloads.GetValueOrDefault(version.Id);
        var places = Disk.PlacesOf(version);
        var isOurs = Downloaded.Has(Folder, version);
        var now = download?.Now;
        if (now is null && !isOurs && UnfinishedOf(version) is { } half) now = half;
        return new VersionNow(places.Count > 0, isOurs, places.Count == 0 ? null : isOurs ? version.Bytes : Disk.SizeOf(places), now is { State: DownloadState.Ready } ? null : now,
            _partOfProgram is { } program && places.Count > 0 && places.All(p => p.StartsWith(program + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)));
    }

    // One that a program before this one began.
    private DownloadNow? UnfinishedOf(FeatureVersion version)
    {
        var folder = Path.Combine(Folder, Downloader.Unfinished, version.Id);
        if (!Directory.Exists(folder)) return null;
        return new DownloadNow(DownloadState.Paused, version.Files.Sum(f => Math.Min(f.Bytes, Length(Path.Combine(folder, f.Name)) + Length(Path.Combine(folder, f.Name + ".part")))), version.Bytes);

        static long Length(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;
    }

    /// <summary>
    /// Copies a version from a folder of the user's, which stays as it is, with the same checks as a download. Null: it has begun; or why not, for
    /// the user, with the name of the file.
    /// </summary>
    public async Task<string?> GetFromFolderAsync(FeatureVersion version, string picked)
    {
        var (folder, whyNot) = FolderSource.Find(picked, version);
        if (folder is null) return whyNot;
        await ForgetAsync(version).ConfigureAwait(false);
        try
        {
            var unfinished = Directory.CreateDirectory(Path.Combine(Folder, Downloader.Unfinished, version.Id)).FullName;
            // So that it goes on from there after a pause, or when the program has ended meanwhile.
            await File.WriteAllTextAsync(Path.Combine(unfinished, FolderSource.Mark), folder).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "The models’ own folder can’t be written.";
        }
        return Get(version) ? null : "That didn’t work. Try again.";
    }

    private string? FolderOf(FeatureVersion version)
    {
        try
        {
            var mark = Path.Combine(Folder, Downloader.Unfinished, version.Id, FolderSource.Mark);
            return File.Exists(mark) ? File.ReadAllText(mark) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Begins to get a version, or goes on with it. False: it can't be had anywhere yet.</summary>
    /// <param name="alsoMetered">Also when the internet costs money or has a limit.</param>
    public bool Get(FeatureVersion version, bool alsoMetered = false)
    {
        var folder = FolderOf(version);
        var from = folder is null ? _from(version) : null;
        if (folder is null && from is null) return false;
        Mark(version, isPaused: false);
        Downloader download;
        lock (_gate)
        {
            if (!_downloads.TryGetValue(version.Id, out download!))
            {
                download = _downloads[version.Id] = folder is not null ? new Downloader(version, Folder, folder, _help) : new Downloader(version, Folder, from!, _help);
                var last = download.Now.State;
                var mine = download;
                download.Changed += () =>
                {
                    var now = mine.Now.State;
                    var arrived = now == DownloadState.Ready && Interlocked.Exchange(ref last, now) != now;
                    if (now != DownloadState.Ready) last = now;
                    Changed?.Invoke();
                    if (arrived) FilesChanged?.Invoke();
                };
            }
        }
        download.Start(alsoMetered);
        return true;
    }

    /// <summary>Pauses until the user goes on with it, also after a new start.</summary>
    public async Task PauseAsync(FeatureVersion version)
    {
        Mark(version, isPaused: true);
        Downloader? download;
        lock (_gate) download = _downloads.GetValueOrDefault(version.Id);
        if (download is not null) await download.PauseAsync().ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>At the start of the program: goes on with what was running when the last one ended.</summary>
    public void GoOn()
    {
        foreach (var version in All)
        {
            var folder = Path.Combine(Folder, Downloader.Unfinished, version.Id);
            if (Directory.Exists(folder) && !File.Exists(Path.Combine(folder, PausedMark)) && !File.Exists(Path.Combine(folder, Downloader.WrongMark))) Get(version);
        }
    }

    private void Mark(FeatureVersion version, bool isPaused)
    {
        var folder = Path.Combine(Folder, Downloader.Unfinished, version.Id);
        try
        {
            if (isPaused && Directory.Exists(folder)) File.WriteAllText(Path.Combine(folder, PausedMark), "");
            else if (!isPaused && Directory.Exists(folder)) foreach (var mark in (string[])[PausedMark, Downloader.WrongMark]) File.Delete(Path.Combine(folder, mark));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is only for the next start.
        }
    }

    /// <summary>Deletes a version that the app has downloaded. Null: done; or why not, for the user.</summary>
    /// <param name="before">Lets go of the files first: the engine stops.</param>
    public async Task<string?> RemoveAsync(FeatureVersion version, Func<Task>? before = null)
    {
        // Not whether all of it is there: when something was in use the last time, the rest still has to go.
        if (Downloaded.FilesOf(Folder, version) is null) return "It was added by hand, so it has to be removed by hand.";
        await ForgetAsync(version).ConfigureAwait(false);
        if (before is not null) await before().ConfigureAwait(false);
        var why = await Task.Run(() => Downloaded.Remove(Folder, version)).ConfigureAwait(false);
        Changed?.Invoke();
        FilesChanged?.Invoke();
        return why;
    }

    /// <summary>Moves all that the app has downloaded to another folder, and gets everything there from now on. Null: done; or why not, or what is left.</summary>
    public async Task<string?> MoveAsync(string to, Func<Task>? before = null)
    {
        var from = Folder;
        to = Path.GetFullPath(to);
        if (string.Equals(from.TrimEnd('\\'), to.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
        // What is half here is got again there: it is not worth copying.
        var running = All.Where(IsRunning).ToList();
        foreach (var version in All) await ForgetAsync(version).ConfigureAwait(false);
        var ours = All.Where(v => Downloaded.Has(from, v)).ToList();
        var why = await Task.Run(() =>
        {
            try
            {
                // Also when there is nothing to copy it has to be a place that can be written to.
                Directory.CreateDirectory(to);
                var test = Path.Combine(to, ".write-test");
                File.WriteAllText(test, "");
                File.Delete(test);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "It can’t write in that folder.";
            }
            return ours.Select(version => Downloaded.Copy(from, to, version, _help.Free)).FirstOrDefault(problem => problem is not null);
        }).ConfigureAwait(false);
        if (why is not null)
        {
            // Only copies of ours were made there.
            foreach (var version in ours) if (Downloaded.Has(to, version)) Downloaded.Remove(to, version);
            foreach (var version in running) Get(version);
            return why;
        }
        lock (_gate) _moved = string.Equals(to, _first, StringComparison.OrdinalIgnoreCase) ? null : to;
        _file?.Write(JsonSerializer.Serialize(new { version = 1, folder = _moved }));
        if (before is not null) await before().ConfigureAwait(false);
        var isLeft = false;
        foreach (var version in All)
        {
            Downloaded.DeleteFolder(Path.Combine(from, Downloader.Unfinished, version.Id));
            if (ours.Contains(version)) isLeft |= Downloaded.Remove(from, version) is not null;
        }
        foreach (var version in running) Get(version);
        Changed?.Invoke();
        FilesChanged?.Invoke();
        return isLeft ? "It is moved. Some files in the old folder were in use, and are still there." : null;
    }

    private bool IsRunning(FeatureVersion version)
    {
        lock (_gate) return _downloads.GetValueOrDefault(version.Id)?.Now.State is DownloadState.Running or DownloadState.NoInternet or DownloadState.Metered;
    }

    /// <summary>What <see cref="FreeUpAsync"/> would free: half downloads that don't run, and a second version of longer requests.</summary>
    public long CanFreeUp() => Unneeded().Sum(u => u.Bytes);

    /// <summary>Deletes those. Only files that the app has downloaded.</summary>
    public async Task FreeUpAsync()
    {
        foreach (var (version, _, isHalf) in Unneeded())
        {
            await ForgetAsync(version).ConfigureAwait(false);
            if (isHalf) Downloaded.DeleteFolder(Path.Combine(Folder, Downloader.Unfinished, version.Id));
            else Downloaded.Remove(Folder, version);
        }
        Changed?.Invoke();
    }

    private List<(FeatureVersion Version, long Bytes, bool IsHalf)> Unneeded()
    {
        var unneeded = new List<(FeatureVersion, long, bool)>();
        var used = Disk.LanguageModel;
        foreach (var version in All)
        {
            if (!IsRunning(version) && UnfinishedOf(version) is { Done: > 0 } half) unneeded.Add((version, half.Done, true));
            if (version.Part == Part.LongerRequests && Downloaded.Has(Folder, version) && used is not null && Disk.PlacesOf(version).Count == 0) unneeded.Add((version, version.Bytes, false));
        }
        return unneeded;
    }

    private async Task ForgetAsync(FeatureVersion version)
    {
        Downloader? download;
        lock (_gate) _downloads.Remove(version.Id, out download);
        if (download is not null) await download.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Done when it is remembered where the models are.</summary>
    public Task Saved => _file?.Written ?? Task.CompletedTask;

    /// <summary>The program ends. What runs goes on at the next start.</summary>
    public async ValueTask DisposeAsync()
    {
        List<Downloader> all;
        lock (_gate) (all, _) = ([.. _downloads.Values], 0);
        foreach (var download in all) await download.DisposeAsync().ConfigureAwait(false);
        await Saved.ConfigureAwait(false);
    }
}
