using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>The engine's <see cref="ModelStore"/>, for the pages.</summary>
internal sealed class RealModels : IModels
{
    private readonly ModelStore _store;
    private readonly Func<Task> _letGo;
    private readonly Dictionary<ModelOf, ModelNow> _now = [];
    private readonly Lock _gate = new();
    private long _canFreeUp;
    private int _asked;

    /// <param name="letGo">Stops the engine, so that no file of a model is open any more.</param>
    public RealModels(ModelStore store, Func<Task>? letGo = null)
    {
        (_store, _letGo) = (store, letGo ?? (() => Task.CompletedTask));
        foreach (var model in Enum.GetValues<ModelOf>()) _now[model] = new ModelNow(false, false, VersionOf(model).Bytes, null);
        store.Changed += Look;
        store.FilesChanged += () => _ = Task.Run(FinishSwitchAsync);
        Look();
    }

    private int _switchTo = -1;

    public void SwitchTo(ModelOf model, bool alsoMetered = false)
    {
        Volatile.Write(ref _switchTo, (int)model);
        Get(model, alsoMetered);
        // It is here already, and only the other one is in its way.
        _ = Task.Run(FinishSwitchAsync);
    }

    private async Task FinishSwitchAsync()
    {
        var to = Volatile.Read(ref _switchTo);
        if (to < 0 || !Downloaded.Has(_store.Folder, VersionOf((ModelOf)to)) || Interlocked.CompareExchange(ref _switchTo, -1, to) != to) return;
        var other = (ModelOf)to == ModelOf.LongerRequests ? ModelOf.LongerRequestsSmaller : ModelOf.LongerRequests;
        if (Downloaded.Has(_store.Folder, VersionOf(other))) await RemoveAsync(other).ConfigureAwait(false);
    }

    private FeatureVersion VersionOf(ModelOf model) => model switch
    {
        ModelOf.Talking => _store.All.First(v => v.Part == Part.Talking),
        ModelOf.LongerRequests => _store.All.First(v => v.Part == Part.LongerRequests),
        ModelOf.LongerRequestsSmaller => _store.All.Last(v => v.Part == Part.LongerRequests),
        _ => _store.All.First(v => v.Part == Part.FaceAndHands),
    };

    /// <summary>Done when what was looked at last is in <see cref="Of"/>.</summary>
    internal Task Looked { get; private set; } = Task.CompletedTask;

    // Reading folders takes a moment, and news can come quicker than that: then once more, and not once for each.
    private void Look()
    {
        lock (_gate)
        {
            if (++_asked > 1) return;
            Looked = Task.Run(() =>
            {
                while (true)
                {
                    int asked;
                    lock (_gate) asked = _asked;
                    var seen = Enum.GetValues<ModelOf>().ToDictionary(m => m, m => Seen(_store.Of(VersionOf(m)), VersionOf(m)));
                    var free = _store.CanFreeUp();
                    bool changed, again;
                    lock (_gate)
                    {
                        changed = free != _canFreeUp || seen.Any(s => _now[s.Key] != s.Value);
                        foreach (var (model, now) in seen) _now[model] = now;
                        _canFreeUp = free;
                        again = _asked != asked;
                        _asked = again ? 1 : 0;
                    }
                    if (changed) Changed?.Invoke();
                    if (!again) return;
                }
            });
        }
    }

    private static ModelNow Seen(VersionNow now, FeatureVersion version) => new(now.IsHere, now.IsOurs, now.Bytes ?? version.Bytes, now.Download is not { } d ? null : new Getting(d.State switch
    {
        DownloadState.Running => GetState.Running,
        DownloadState.NoInternet => GetState.NoInternet,
        DownloadState.Metered => GetState.Metered,
        DownloadState.NoSpace => GetState.NoSpace,
        DownloadState.WrongFile => GetState.WrongFile,
        DownloadState.Failed => GetState.Failed,
        _ => GetState.Paused,
    }, d.Done, d.Total, d.BytesPerSecond, d.Left, d.Missing, d.Says), now.IsPartOfProgram);

    public bool CanDownload => _store.CanDownload(VersionOf(ModelOf.Talking));

    public bool IsMetered => Metered.Now();

    public ModelNow Of(ModelOf model)
    {
        lock (_gate) return _now[model];
    }

    public string Folder => _store.Folder;

    public long CanFreeUp
    {
        get
        {
            lock (_gate) return _canFreeUp;
        }
    }

    public event Action? Changed;

    public void Get(ModelOf model, bool alsoMetered = false) => Task.Run(() => _store.Get(VersionOf(model), alsoMetered));

    public Task<string?> GetFromFolderAsync(ModelOf model, string folder) => Task.Run(async () =>
    {
        var why = await _store.GetFromFolderAsync(VersionOf(model), folder).ConfigureAwait(false);
        // Either version of longer requests will do.
        return why is not null && model == ModelOf.LongerRequests && await _store.GetFromFolderAsync(VersionOf(ModelOf.LongerRequestsSmaller), folder).ConfigureAwait(false) is null ? null : why;
    });

    public void Pause(ModelOf model) => Task.Run(() => _store.PauseAsync(VersionOf(model)));

    public Task<string?> RemoveAsync(ModelOf model) => Task.Run(() => _store.RemoveAsync(VersionOf(model), _letGo));

    public Task<string?> MoveAsync(string folder) => Task.Run(() => _store.MoveAsync(folder, _letGo));

    public Task FreeUpAsync() => Task.Run(_store.FreeUpAsync);
}
