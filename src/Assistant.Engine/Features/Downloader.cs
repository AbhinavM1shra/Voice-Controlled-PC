using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Assistant.Voice;

/// <summary>How a download is doing.</summary>
public enum DownloadState
{
    /// <summary>Not begun, or paused by the user.</summary>
    Paused,

    Running,

    /// <summary>The internet, or the place it comes from, doesn't answer. It goes on by itself.</summary>
    NoInternet,

    /// <summary>The internet costs money or has a limit. It goes on by itself with another one, or when the user says so.</summary>
    Metered,

    /// <summary>Everything is there, was checked, and is in its place.</summary>
    Ready,

    /// <summary>There is not enough room. It goes on when the user has made some.</summary>
    NoSpace,

    /// <summary>A file was not what it should be, twice. It was not used.</summary>
    WrongFile,

    /// <summary>Something else: <see cref="DownloadNow.Problem"/> says it.</summary>
    Failed,
}

/// <summary>A download at one moment.</summary>
/// <param name="BytesPerSecond">Over the last seconds; 0: it doesn't run.</param>
/// <param name="Missing">With <see cref="DownloadState.NoSpace"/>: how many bytes of room are missing.</param>
/// <param name="Problem">For the log and a report; not for the user.</param>
/// <param name="Says">For the user, when there is more to say than the state: which file was wrong.</param>
public sealed record DownloadNow(DownloadState State, long Done, long Total, double BytesPerSecond = 0, long Missing = 0, string? Problem = null, string? Says = null)
{
    public double Percent => Total == 0 ? 100 : 100.0 * Done / Total;

    /// <summary>Null: not known yet.</summary>
    public TimeSpan? Left => BytesPerSecond > 0 ? TimeSpan.FromSeconds((Total - Done) / BytesPerSecond) : null;
}

/// <summary>
/// Gets the files of one version of a feature. Each file comes under another name into a folder of its own, and goes on where it stopped,
/// also after the program has ended. Only when all of them have the right size and SHA-256 are they put in their places, and
/// written down as ours (<see cref="Downloaded"/>). Two programs never write the same files.
/// </summary>
public sealed class Downloader : IAsyncDisposable
{
    /// <summary>In the folder with the models. What is in it is not finished.</summary>
    public const string Unfinished = ".unfinished";

    /// <summary>Beside its files: what came was wrong, also the second time.</summary>
    internal const string WrongMark = ".wrong";

    /// <summary>The user is asked before more than this.</summary>
    public const long AskFrom = 100_000_000;

    /// <summary>Left free, so that Windows does not run full.</summary>
    internal const long Spare = 500_000_000;

    private readonly FeatureVersion _version;
    private readonly string _models;
    private readonly string _unfinished;
    private readonly Uri _from;
    private readonly HttpClient _http;
    private readonly DownloadHelp _help;
    private readonly Lock _gate = new();
    private readonly Queue<(long At, long Done)> _speed = new();
    private CancellationTokenSource? _stop;
    private Task _work = Task.CompletedTask;
    private DownloadNow _now;
    private long _done;

    /// <param name="models">The folder with the models.</param>
    /// <param name="folder">Its files, as <see cref="FolderSource.Find"/> gives it.</param>
    public Downloader(FeatureVersion version, string models, string folder, DownloadHelp? help = null)
        : this(version, models, FolderSource.Handler.Place, (help ?? new DownloadHelp()) with { Handler = new FolderSource.Handler(folder), IsMetered = () => false }) => _folder = folder;

    private readonly string? _folder;

    /// <param name="from">Where the version's folder is: <see cref="DownloadPlace"/>.</param>
    public Downloader(FeatureVersion version, string models, Uri from, DownloadHelp? help = null)
    {
        if (version.Files.Count == 0) throw new ArgumentException($"It is not known which files {version.Id} has.", nameof(version));
        foreach (var file in version.Files) Downloaded.Inside(models, file.Name); // throws when a name leads outside
        (_version, _models, _from, _help) = (version, Path.GetFullPath(models), from, help ?? new DownloadHelp());
        _unfinished = Path.Combine(_models, Unfinished, version.Id);
        _http = new HttpClient(_help.Handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), AutomaticDecompression = DecompressionMethods.None }, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _done = Downloaded.Has(_models, version) ? version.Bytes : version.Files.Sum(Arrived);
        _now = new DownloadNow(_done == version.Bytes && Downloaded.Has(_models, version) ? DownloadState.Ready : DownloadState.Paused, _done, version.Bytes);
    }

    public FeatureVersion Version => _version;

    public DownloadNow Now
    {
        get
        {
            lock (_gate) return _now;
        }
    }

    /// <summary>So much is still missing that the user should say yes first.</summary>
    public bool IsLarge => Now.Total - Now.Done > AskFrom;

    /// <summary><see cref="Now"/> is another one: several times a second while it runs. Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>Begins, or goes on.</summary>
    /// <param name="alsoMetered">Also when the internet costs money or has a limit.</param>
    public void Start(bool alsoMetered = false)
    {
        lock (_gate)
        {
            if (_stop is { IsCancellationRequested: false } || _now.State == DownloadState.Ready) return;
            var stop = _stop = new CancellationTokenSource();
            var before = _work;
            _work = Task.Run(async () =>
            {
                await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await RunAsync(alsoMetered, stop).ConfigureAwait(false);
            });
        }
    }

    /// <summary>Stops; what has arrived stays there. Done when nothing is written any more.</summary>
    public Task PauseAsync()
    {
        lock (_gate)
        {
            _stop?.Cancel();
            return _work;
        }
    }

    /// <summary>Takes away what has arrived of an unfinished download.</summary>
    public async Task DropAsync()
    {
        await PauseAsync().ConfigureAwait(false);
        if (Now.State == DownloadState.Ready) return;
        Downloaded.DeleteFolder(_unfinished);
        Say(DownloadState.Paused, done: 0);
    }

    public async ValueTask DisposeAsync()
    {
        await PauseAsync().ConfigureAwait(false);
        _http.Dispose();
    }

    private async Task RunAsync(bool alsoMetered, CancellationTokenSource stop)
    {
        FileStream? only = null;
        try
        {
            Directory.CreateDirectory(_unfinished);
            try
            {
                // As long as this is open, no other program can open it.
                only = new FileStream(Path.Combine(_unfinished, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException e)
            {
                Say(DownloadState.Failed, problem: $"another program is getting it: {e.Message}");
                return;
            }
            _done = _version.Files.Sum(Arrived);
            var failures = 0;
            while (true)
            {
                if (_version.Bytes - _done + Spare is var needs && _help.Free(_models) is var free && needs > free && _version.Bytes > _done)
                {
                    Say(DownloadState.NoSpace, missing: needs - free);
                    return;
                }
                if (!alsoMetered && _help.IsMetered() && _version.Files.Any(f => Arrived(f) < f.Bytes))
                {
                    Say(DownloadState.Metered);
                    await Task.Delay(_help.LookAgain, stop.Token).ConfigureAwait(false);
                    continue;
                }
                try
                {
                    _speed.Clear();
                    Say(DownloadState.Running);
                    foreach (var file in _version.Files)
                    {
                        var before = _done;
                        await GetAsync(file, alsoMetered, stop.Token).ConfigureAwait(false);
                        if (_done > before) failures = 0;
                    }
                    PutInPlace();
                    only.Dispose();
                    Downloaded.DeleteFolder(_unfinished);
                    Say(DownloadState.Ready, done: _version.Bytes);
                    return;
                }
                catch (NowMeteredException)
                {
                    // The loop looks at it again.
                }
                catch (Exception e) when (IsInternet(e, stop.Token))
                {
                    Say(DownloadState.NoInternet, problem: e.Message);
                    // 2, 4, 8 seconds, and never more than half a minute: the internet can be away for hours.
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(_help.TryAgain.TotalMilliseconds * Math.Pow(2, Math.Min(failures++, 10)), _help.LongestWait.TotalMilliseconds)), stop.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Say(DownloadState.Paused);
        }
        catch (WrongFileException e)
        {
            // It was wrong twice. The user can try again; the next start of the program doesn't by itself, with gigabytes each time.
            try
            {
                Directory.CreateDirectory(_unfinished);
                File.WriteAllText(Path.Combine(_unfinished, WrongMark), "");
            }
            catch (Exception fails) when (fails is IOException or UnauthorizedAccessException) { }
            Say(DownloadState.WrongFile, problem: e.Message, says: _folder is null ? null : $"“{FolderSource.Short(e.File)}” is not the right file");
        }
        catch (IOException e) when (IsFull(e))
        {
            Say(DownloadState.NoSpace, missing: Math.Max(1, _version.Bytes - _done + Spare - _help.Free(_models)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Whatever it was: it must not look as if it still ran.
            Say(DownloadState.Failed, problem: $"{e.GetType().Name}: {e.Message}", says: _folder is not null && e is IOException or UnauthorizedAccessException ? FolderSource.Gone : null);
        }
        finally
        {
            only?.Dispose();
            lock (_gate)
            {
                // "Start" works again, also after it stopped by itself.
                if (_stop == stop) _stop = null;
            }
        }
    }

    private sealed class WrongFileException(FeatureFile file, string message) : Exception(message)
    {
        public FeatureFile File => file;
    }

    private sealed class NowMeteredException : Exception;

    private string Partly(FeatureFile file) => Downloaded.Inside(_unfinished, file.Name + ".part");

    private string Whole(FeatureFile file) => Downloaded.Inside(_unfinished, file.Name);

    /// <summary>How much of a file is there. One without ".part" was checked before it got its name.</summary>
    private long Arrived(FeatureFile file) => new FileInfo(Whole(file)) is { Exists: true } whole && whole.Length == file.Bytes ? file.Bytes
        : new FileInfo(Partly(file)) is { Exists: true } part ? Math.Min(part.Length, file.Bytes)
        : 0;

    private async Task GetAsync(FeatureFile file, bool alsoMetered, CancellationToken stop)
    {
        var (whole, part) = (Whole(file), Partly(file));
        if (Arrived(file) == file.Bytes && File.Exists(whole)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        for (var attempt = 1; ; attempt++)
        {
            await FetchAsync(file, part, alsoMetered, stop).ConfigureAwait(false);
            var sha = await HashAsync(part, stop).ConfigureAwait(false);
            if (string.Equals(sha, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(part, whole, overwrite: true);
                return;
            }
            // Something went wrong on the way, or it is another file there. Once more from the beginning, and then it is the latter.
            Drop(file, part);
            if (attempt == 2) throw new WrongFileException(file, $"{file.Name}: SHA-256 is {sha}, and should be {file.Sha256}");
        }
    }

    private void Drop(FeatureFile file, string part)
    {
        Count(-Math.Min(new FileInfo(part).Length, file.Bytes));
        File.Delete(part);
    }

    private async Task FetchAsync(FeatureFile file, string part, bool alsoMetered, CancellationToken stop)
    {
        var there = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (there > file.Bytes)
        {
            File.Delete(part);
            there = 0;
        }
        if (there == file.Bytes && there > 0) return;
        using var ask = new HttpRequestMessage(HttpMethod.Get, new Uri(_from, string.Join('/', file.Name.Split('/').Select(Uri.EscapeDataString))));
        if (there > 0) ask.Headers.Range = new RangeHeaderValue(there, null);
        using var answer = await Within(_http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, stop), stop).ConfigureAwait(false);
        if (answer.StatusCode is >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests) throw new HttpRequestException($"the server says {(int)answer.StatusCode}", new IOException());
        answer.EnsureSuccessStatusCode();
        // A server that doesn't know how to go on sends all of it again.
        var goesOn = answer.StatusCode == HttpStatusCode.PartialContent && answer.Content.Headers.ContentRange?.From == there;
        if (!goesOn && there > 0) Count(-there);
        if (!goesOn) there = 0;
        if (answer.Content.Headers.ContentLength is { } length && there + length != file.Bytes) throw new WrongFileException(file, $"{file.Name}: {there + length} bytes, and should be {file.Bytes}");

        await using var to = new FileStream(part, goesOn ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16, FileOptions.Asynchronous);
        await using var from = await answer.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
        var buffer = new byte[1 << 17];
        var (looked, said) = (Environment.TickCount64, 0L);
        while (await Within(from.ReadAsync(buffer, stop).AsTask(), stop).ConfigureAwait(false) is > 0 and var read)
        {
            if (there + read > file.Bytes) throw new WrongFileException(file, $"{file.Name}: more than {file.Bytes} bytes");
            await to.WriteAsync(buffer.AsMemory(0, read), stop).ConfigureAwait(false);
            there += read;
            Count(read);
            var now = Environment.TickCount64;
            if (now - said >= 200)
            {
                said = now;
                Say(DownloadState.Running);
            }
            if (now - looked < _help.LookAgain.TotalMilliseconds) continue;
            looked = now;
            if (!alsoMetered && _help.IsMetered()) throw new NowMeteredException();
        }
        await to.FlushAsync(stop).ConfigureAwait(false);
        if (there < file.Bytes) throw new HttpRequestException("it ended too early", new IOException());
    }

    /// <summary>A connection can be open and give nothing for ever.</summary>
    private async Task<T> Within<T>(Task<T> work, CancellationToken stop)
    {
        try
        {
            return await work.WaitAsync(_help.LongestSilence, stop).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new HttpRequestException("nothing comes any more", e);
        }
    }

    private static async Task<string> HashAsync(string path, CancellationToken stop)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, stop).ConfigureAwait(false));
    }

    // What is broken off is tried again. A server that says "there is no such file" is not that.
    private static bool IsInternet(Exception e, CancellationToken stop) => !stop.IsCancellationRequested
        // A connection that isn't made in time is an OperationCanceledException, too.
        && (e is HttpRequestException { StatusCode: null } or HttpIOException or OperationCanceledException || e is IOException { InnerException: System.Net.Sockets.SocketException });

    // ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL
    private static bool IsFull(IOException e) => (e.HResult & 0xFFFF) is 0x70 or 0x27;

    /// <summary>
    /// All of them are checked by now. First it is written down which ones are ours, so that a program that ends in the middle still
    /// knows it, and then they move: that is one step for each, because it is the same drive.
    /// </summary>
    private void PutInPlace()
    {
        var ours = new List<string>();
        foreach (var file in _version.Files)
        {
            var place = Downloaded.Inside(_models, file.Name);
            // Somebody has put one there by hand: it stays theirs, and is not touched.
            if (File.Exists(place) && !Downloaded.IsOurs(_models, _version, file.Name) && File.Exists(Whole(file))) continue;
            ours.Add(file.Name);
        }
        Downloaded.Remember(_models, _version, ours);
        foreach (var name in ours)
        {
            var (from, to) = (Downloaded.Inside(_unfinished, name), Downloaded.Inside(_models, name));
            if (!File.Exists(from)) continue; // moved before the program ended
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to, overwrite: true);
        }
    }

    private void Count(long bytes) => Interlocked.Add(ref _done, bytes);

    private void Say(DownloadState state, long? done = null, long missing = 0, string? problem = null, string? says = null)
    {
        lock (_gate)
        {
            if (done is { } known) _done = known;
            var (now, at) = (Interlocked.Read(ref _done), Environment.TickCount64);
            var speed = 0.0;
            if (state == DownloadState.Running)
            {
                _speed.Enqueue((at, now));
                while (_speed.Count > 1 && at - _speed.Peek().At > 5000) _speed.Dequeue();
                var (first, had) = _speed.Peek();
                if (at - first >= 500) speed = Math.Max(0, (now - had) * 1000.0 / (at - first));
            }
            var said = new DownloadNow(state, now, _version.Bytes, speed, missing, problem, says);
            if (said == _now) return;
            _now = said;
        }
        Changed?.Invoke();
    }
}

/// <summary>What a download asks of the PC. The tests say something else here.</summary>
public sealed record DownloadHelp
{
    /// <summary>The internet costs money or has a limit, as Windows knows it.</summary>
    public Func<bool> IsMetered { get; init; } = Metered.Now;

    /// <summary>How many bytes are free on the drive of a folder.</summary>
    public Func<string, long> Free { get; init; } = folder => (long)(PcFacts.Free(folder) * (1L << 30));

    public HttpMessageHandler? Handler { get; init; }

    /// <summary>So often it looks whether the internet is another one.</summary>
    public TimeSpan LookAgain { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The first wait after the internet went away. Each one after it is twice as long, up to <see cref="LongestWait"/>.</summary>
    public TimeSpan TryAgain { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan LongestWait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>When nothing comes for so long, the connection is as good as gone.</summary>
    public TimeSpan LongestSilence { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>Where the files come from. This is the only place with an address.</summary>
public static class DownloadPlace
{
    /// <summary>Our own copies of the models; null: there are none yet, so the app offers no downloads. It has to end with "/".</summary>
    public static Uri? Ours { get; set; }

    /// <summary>The folder of one version there.</summary>
    public static Uri? Of(FeatureVersion version) => Ours is { } all ? new Uri(all, version.Id + "/") : null;
}

/// <summary>Whether the internet costs money or has a limit.</summary>
public static class Metered
{
    public static bool Now()
    {
        try
        {
            return Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost() is { } cost
                && (cost.NetworkCostType is Windows.Networking.Connectivity.NetworkCostType.Fixed or Windows.Networking.Connectivity.NetworkCostType.Variable || cost.Roaming || cost.OverDataLimit);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Which files in the folder with the models were put there by our own downloader. Only those are ever removed or moved: a model that
/// somebody has put there by hand is theirs.
/// </summary>
public static class Downloaded
{
    /// <summary>In the folder with the models: one small file for each version.</summary>
    public const string Folder = ".downloaded";

    private const int Format = 1;

    private sealed record Saved(int Version, string Id, IReadOnlyList<string> Files);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private static string FileOf(string models, FeatureVersion version) => Path.Combine(models, Folder, version.Id + ".json");

    /// <summary>A file in a folder. A name that would lead out of it is a mistake or an attack.</summary>
    internal static string Inside(string folder, string name)
    {
        var root = Path.GetFullPath(folder);
        var path = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
        // A whole drive, "D:\\", has its backslash already.
        return !Path.IsPathRooted(name) && path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && path.Length > root.Length ? path : throw new ArgumentException($"\"{name}\" is not a file in the folder.", nameof(name));
    }

    /// <summary>The files of a version that are ours, or null: the downloader never got it.</summary>
    public static IReadOnlyList<string>? FilesOf(string models, FeatureVersion version)
    {
        try
        {
            var saved = File.Exists(FileOf(models, version)) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(FileOf(models, version)), Json) : null;
            // Only names that this version has: a file that was changed by hand can't make us delete something else.
            return saved?.Files is { } names ? [.. names.Where(name => version.Files.Any(f => f.Name == name))] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // then nothing is removed
        }
    }

    internal static bool IsOurs(string models, FeatureVersion version, string name) => FilesOf(models, version)?.Contains(name) == true;

    /// <summary>Our downloader has got it, and all of it is there.</summary>
    public static bool Has(string models, FeatureVersion version) => version.Files.Count > 0 && FilesOf(models, version) is not null
        && version.Files.All(f => new FileInfo(Inside(models, f.Name)) is { Exists: true } file && file.Length == f.Bytes);

    /// <summary>All files of a version are there, whoever put them there.</summary>
    public static bool IsThere(string models, FeatureVersion version) => version.Files.Count > 0
        && version.Files.All(f => new FileInfo(Inside(models, f.Name)) is { Exists: true } file && file.Length == f.Bytes);

    internal static void Remember(string models, FeatureVersion version, IReadOnlyList<string> files)
    {
        Directory.CreateDirectory(Path.Combine(models, Folder));
        var file = FileOf(models, version);
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(new Saved(Format, version.Id, files), Json));
        File.Move(file + ".new", file, overwrite: true);
    }

    /// <summary>Deletes what the downloader has put there for a version, and nothing else. Null: done; or why not.</summary>
    public static string? Remove(string models, FeatureVersion version)
    {
        if (FilesOf(models, version) is not { } files) return "It was added by hand.";
        try
        {
            foreach (var name in files)
            {
                var path = Inside(models, name);
                File.Delete(path);
                // Its folders go with it when nothing else is in them.
                for (var folder = Path.GetDirectoryName(path)!; folder.Length > Path.GetFullPath(models).Length && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any(); folder = Path.GetDirectoryName(folder)!) Directory.Delete(folder);
            }
            File.Delete(FileOf(models, version)); // last, so that it can be done again when something was in use
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "Some of it is in use. Restart the PC and try again.";
        }
    }

    /// <summary>Copies what the downloader has put into one folder to another one. The old files stay until <see cref="Remove"/>. Null: done; or why not.</summary>
    public static string? Copy(string from, string to, FeatureVersion version, Func<string, long> free, CancellationToken stop = default)
    {
        if (FilesOf(from, version) is not { } files) return "It was added by hand.";
        if (string.Equals(Path.GetFullPath(from).TrimEnd('\\'), Path.GetFullPath(to).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "It is there already.";
        var sizes = version.Files.Where(f => files.Contains(f.Name)).ToList();
        var copied = new List<string>();
        var why = CopyAll();
        // What was copied until then is ours, and of no use.
        if (why is not null) foreach (var name in copied) TryDelete(Inside(to, name));
        return why;

        string? CopyAll()
        {
            try
            {
                Directory.CreateDirectory(to);
                if (sizes.Sum(f => f.Bytes) + Downloader.Spare > free(to)) return "There is not enough room.";
                foreach (var file in sizes)
                {
                    stop.ThrowIfCancellationRequested();
                    var place = Inside(to, file.Name);
                    // Somebody has put one there by hand: it stays theirs. But it must be the same one, because ours is deleted afterwards.
                    if (File.Exists(place) && !IsOurs(to, version, file.Name))
                    {
                        if (!IsWhole(place, file)) return $"There is another “{Path.GetFileName(file.Name)}” in that folder already.";
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                    copied.Add(file.Name + ".part");
                    File.Copy(Inside(from, file.Name), place + ".part", overwrite: true);
                    if (new FileInfo(place + ".part").Length != file.Bytes) return "A file did not arrive whole.";
                    copied.Add(file.Name);
                    File.Move(place + ".part", place, overwrite: true);
                }
                Remember(to, version, [.. sizes.Select(f => f.Name).Where(copied.Contains)]);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "It could not be written there.";
            }
        }
    }

    private static bool IsWhole(string path, FeatureFile file)
    {
        using var there = File.OpenRead(path);
        return there.Length == file.Bytes && Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(there)) == file.Sha256;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is only in the way.
        }
    }

    internal static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            // The folder for all unfinished ones, when this was the last.
            if (Path.GetDirectoryName(folder) is { } above && Path.GetFileName(above) == Downloader.Unfinished && Directory.Exists(above) && !Directory.EnumerateFileSystemEntries(above).Any()) Directory.Delete(above);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is only in the way, and goes the next time.
        }
    }
}
