using System.Text.Json;
using System.Text.RegularExpressions;
using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>What updates ask of the PC. The tests say something else here.</summary>
internal sealed record UpdateHelp
{
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;

    /// <summary>The internet costs money or has a limit, as Windows knows it.</summary>
    public Func<bool> IsMetered { get; init; } = Metered.Now;

    /// <summary>After there was no answer.</summary>
    public TimeSpan TryAgain { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>A version that has been ready for so long is spoken of once.</summary>
    public TimeSpan AsksAfter { get; init; } = TimeSpan.FromDays(3);

    /// <summary>For the lines of the app.</summary>
    public Action<string, Exception?> Note { get; init; } = (_, _) => { };
}

/// <summary>
/// New versions in an installed copy: looks for them, gets them, and installs them at the next start or when the user says so. Before the
/// first new one it keeps the package of this version, to put it back when the new one doesn't start.
/// </summary>
internal sealed partial class RealUpdates : IUpdates
{
    /// <summary>In the package of a version: what is new in it, one thing on each line. It is also Velopack's text about the version.</summary>
    public const string NewsFile = "WhatsNew.md";

    private readonly IUpdatePackages? _packages;
    private readonly UpdateMemory _memory;
    private readonly UpdateHelp _help;
    private readonly string _version, _cache;
    private readonly IReadOnlyList<string> _options;
    private readonly Lock _gate = new();
    private UpdateWishes _wishes = new();
    private UpdateNow _now;
    private UpdatePackage? _found;
    private Task _work = Task.CompletedTask;
    private DateTimeOffset _next = DateTimeOffset.MinValue;
    private CancellationTokenSource? _stop;

    /// <param name="packages">Null: there is no place that new versions come from.</param>
    /// <param name="version">This one.</param>
    /// <param name="cache">Where the package of this version is kept.</param>
    /// <param name="options">What the app was started with, for the next start.</param>
    /// <param name="news">The text about this version; null: there is none.</param>
    /// <param name="hasPlace">False: the packages are only there to put an older version back.</param>
    public RealUpdates(IUpdatePackages? packages, UpdateMemory memory, string version, string cache, IReadOnlyList<string> options, string? news = null, UpdateHelp? help = null, bool hasPlace = true)
    {
        CanUpdate = packages is not null && hasPlace;
        (_packages, _memory, _version, _cache, _options, _help) = (packages, memory, version, cache, options, help ?? new UpdateHelp());
        _now = new UpdateNow(Looked: memory.Notes.Looked);
        if (memory.Notes.HasNews && news is not null && Read(news) is { Count: > 0 } all) WhatsNew = all;
        WentBackFrom = memory.Notes.WentBackFrom is { } bad && bad != version ? bad : null;
        if (IsReady(out var ready)) _now = _now with { State = UpdateState.Ready, Version = ready.Version };
    }

    public bool CanUpdate { get; }

    public UpdateNow Now
    {
        get
        {
            lock (_gate) return _now;
        }
    }

    public event Action? Changed;

    public void Use(UpdateWishes wishes)
    {
        bool stops, looks;
        lock (_gate)
        {
            if (wishes == _wishes) return;
            stops = !wishes.MayAsk || _wishes.Early && !wishes.Early;
            looks = wishes.MayAsk && (!_wishes.MayAsk || wishes.Early != _wishes.Early);
            _wishes = wishes;
            if (stops) _stop?.Cancel();
            if (looks) _next = DateTimeOffset.MinValue;
        }
        // Somebody who doesn't want early versions any more doesn't get the one that waits, either.
        if (!wishes.Early && _memory.Notes is { Ready: not null, ReadyIsEarly: true })
        {
            _memory.Change(n => n with { Ready = null, ReadySince = null });
            Say(new UpdateNow(Looked: Now.Looked));
        }
        Changed?.Invoke();
    }

    public Task CheckAsync() => LookAsync(asked: true);

    public Task GetAsync()
    {
        lock (_gate)
        {
            if (!_work.IsCompleted || _found is null) return _work;
            return _work = Task.Run(() => TryAsync(() => DownloadAsync(_found, alsoMetered: true), asked: true));
        }
    }

    public Task TickAsync() => CanUpdate && _wishes.MayAsk && _help.Clock() >= _next ? LookAsync(asked: false) : Task.CompletedTask;

    private Task LookAsync(bool asked)
    {
        lock (_gate)
        {
            if (!CanUpdate || !_wishes.MayAsk) return Task.CompletedTask;
            if (!_work.IsCompleted) return _work;
            return _work = Task.Run(() => TryAsync(() => LookAndGetAsync(asked), asked));
        }
    }

    // Nothing that goes wrong here may disturb the user, unless they have asked.
    private async Task TryAsync(Func<Task> work, bool asked)
    {
        var before = Now;
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            lock (_gate) _next = _help.Clock() + _help.TryAgain;
            if (e is not OperationCanceledException) _help.Note($"  (updates: {e.GetType().Name}: {e.Message})", null);
            // What waits here is still good.
            if (IsReady(out var ready)) Say(before with { State = UpdateState.Ready, Version = ready.Version });
            else if (asked && e is not OperationCanceledException) Say(before with { State = UpdateState.NoAnswer });
            else Say(before.State is UpdateState.Looking or UpdateState.Getting ? new UpdateNow(Looked: before.Looked) : before);
        }
    }

    private async Task LookAndGetAsync(bool asked)
    {
        var wishes = _wishes;
        if (asked) Say(Now with { State = UpdateState.Looking });
        var found = await _packages!.FindAsync(wishes.Early).ConfigureAwait(false);
        var looked = _help.Clock();
        lock (_gate) (_next, _found) = (looked + TimeSpan.FromHours(wishes.EveryHours), found);
        _memory.Change(n => n with { Looked = looked });
        LookForMessage();
        if (IsReady(out var ready) && (found is null || !UpdateMemory.IsNewer(found.Version, ready.Version))) Say(new UpdateNow(UpdateState.Ready, ready.Version, 100, looked));
        // One that didn't start is as if it wasn't there, until there is a newer one.
        else if (found is null || _memory.Notes.Bad.Contains(found.Version)) Say(new UpdateNow(UpdateState.UpToDate, Looked: looked));
        else
        {
            Say(new UpdateNow(UpdateState.There, found.Version, 0, looked));
            if (wishes.ByThemselves) await DownloadAsync(found, alsoMetered: !wishes.AsksWhenMetered).ConfigureAwait(false);
        }
    }

    private async Task DownloadAsync(UpdatePackage found, bool alsoMetered)
    {
        if (!alsoMetered && _help.IsMetered()) return; // it stays "there", and the user can get it
        using var stop = new CancellationTokenSource();
        lock (_gate) _stop = stop;
        try
        {
            Say(Now with { State = UpdateState.Getting, Version = found.Version, Percent = 0 });
            await _packages!.GetAsync(found, percent => Say(Now with { State = UpdateState.Getting, Version = found.Version, Percent = percent }), stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            lock (_gate) _stop = null;
        }
        // Now, while there is time: when the user wants to restart, that should be quick.
        var kept = _packages.FileOfThis(_version) is { } own ? KeptPackage.Keep(own, _cache) : null;
        _memory.Change(n => n with { Ready = found.Version, ReadyIsEarly = found.IsEarly, ReadySince = _help.Clock(), HasAsked = false, Installs = 0, Before = kept is null ? null : _version, BeforePackage = kept });
        Say(Now with { State = UpdateState.Ready, Version = found.Version, Percent = 100 });
    }

    private bool IsReady(out UpdatePackage package)
    {
        package = null!;
        var notes = _memory.Notes;
        if (_packages is null || notes.Ready is not { } wanted || notes.Bad.Contains(wanted)) return false;
        try
        {
            if (_packages.Here() is not { } here || here.Version != wanted) return false;
            package = here;
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    public void AskRestart() => RestartAsked?.Invoke();

    public event Action? RestartAsked;

    public void StartAgain()
    {
        try
        {
            using var _ = System.Diagnostics.Process.Start(Environment.ProcessPath!, _options);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _help.Note($"  (updates: not started again: {e.Message})", null);
        }
    }

    public bool AsksToRestart()
    {
        var notes = _memory.Notes;
        if (Now.State != UpdateState.Ready || notes.HasAsked || notes.ReadySince is not { } since || _help.Clock() - since < _help.AsksAfter) return false;
        _memory.Change(n => n with { HasAsked = true });
        return true;
    }

    public bool InstallNow()
    {
        if (!IsReady(out var package)) return false;
        return Install(package, null);
    }

    /// <summary>
    /// The app was just started, and nothing of it runs yet. True: another version is being installed, so this program has to end now, and that one
    /// starts then. That is the new one, or the one before when this one has not come up twice.
    /// </summary>
    /// <param name="byThemselves">The user wants new versions to be installed at a start.</param>
    public static bool GoesToAnother(RealUpdates updates, bool byThemselves, string? goBackTo)
    {
        if (goBackTo is not null) return updates.Install(null, goBackTo);
        // Not again and again, when it doesn't work.
        return byThemselves && updates._memory.Notes.Installs < UpdateMemory.MostStarts && updates.IsReady(out var package) && updates.Install(package, null);
    }

    private bool Install(UpdatePackage? package, string? file)
    {
        _memory.Change(n => n with { Installs = n.Installs + 1 }, atOnce: true);
        try
        {
            _packages!.Install(package, file, _options);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _help.Note($"  (updates: not installed: {e.GetType().Name}: {e.Message})", null);
            return false;
        }
    }

    public IReadOnlyList<News>? WhatsNew { get; private set; }

    public string? WentBackFrom { get; private set; }

    public void Seen()
    {
        (WhatsNew, WentBackFrom) = (null, null);
        _memory.Change(n => n with { HasNews = false, WentBackFrom = null });
    }

    public void Started() => _memory.Started();

    public Task Saved => _memory.Written;

    public DeveloperMessage? Message { get; private set; }

    public void ReadMessage()
    {
        if (Message is not { } message) return;
        Message = null;
        _memory.Change(n => n with { ReadMessage = message.Id });
        Changed?.Invoke();
    }

    private void LookForMessage()
    {
        try
        {
            if (_packages!.ReadMessage() is not { } text) return;
            using var all = JsonDocument.Parse(text);
            var (id, title, words) = (Text("id"), Text("title"), Text("text"));
            if (id.Length == 0 || title.Length == 0 || id == _memory.Notes.ReadMessage || id == Message?.Id) return;
            Message = new DeveloperMessage(id, title, words);
            Changed?.Invoke();

            string Text(string name) => all.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // It was only words.
        }
    }

    /// <summary>"- **Better at Indian names**: Speech recognition was updated" on each line. Other lines are for whoever reads the file.</summary>
    internal static IReadOnlyList<News> Read(string text) => [.. NewsLine().Matches(text).Select(m => new News(m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim()))];

    [GeneratedRegex(@"^- \*\*(.+?)\*\*:?[ \t]*(.*?)\r?$", RegexOptions.Multiline)]
    private static partial Regex NewsLine();

    private void Say(UpdateNow now)
    {
        lock (_gate)
        {
            if (now == _now) return;
            _now = now;
        }
        Changed?.Invoke();
    }

    /// <summary>For an installed copy that has just been started.</summary>
    /// <param name="place">A folder for tests; null: our own address, if there is one.</param>
    /// <param name="goBackTo">The package to put back, when this version has not come up twice.</param>
    public static RealUpdates OfThisCopy(string? place, IReadOnlyList<string> options, out string? goBackTo)
    {
        var folders = AppFolders.Now;
        var memory = new UpdateMemory(folders.Own);
        goBackTo = memory.Begin(AppInfo.Version, File.Exists);
        var news = Path.Combine(AppContext.BaseDirectory, NewsFile);
        // Going back needs the installer, but no place that versions come from.
        var from = place ?? UpdatePlace.Ours;
        return new RealUpdates(from is not null ? new VelopackPackages(from) : goBackTo is not null ? new VelopackPackages(folders.Cache) : null, memory, AppInfo.Version, folders.Cache, options, File.Exists(news) ? File.ReadAllText(news) : null, hasPlace: from is not null);
    }
}
