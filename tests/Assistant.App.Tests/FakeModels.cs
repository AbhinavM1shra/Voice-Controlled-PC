using Assistant.App.Engine;

namespace Assistant.App.Tests;

/// <summary>Models that are what a test says they are, and remember what was asked of them.</summary>
internal sealed class FakeModels(bool canDownload = true) : IModels
{
    private readonly Dictionary<ModelOf, ModelNow> _now = new()
    {
        [ModelOf.Talking] = new(true, true, 660_000_000, null), [ModelOf.LongerRequests] = new(false, false, 4_054_068_155, null),
        [ModelOf.LongerRequestsSmaller] = new(false, false, 2_290_763_722, null), [ModelOf.FaceAndHands] = new(false, false, 12_000_000, null),
    };

    public List<string> Asked { get; } = [];

    public static FakeModels AllByHand()
    {
        var models = new FakeModels(canDownload: false);
        foreach (var model in (ModelOf[])[ModelOf.Talking, ModelOf.LongerRequests, ModelOf.FaceAndHands]) models.Set(model, m => m with { IsHere = true, IsOurs = false });
        return models;
    }

    public bool CanDownload => canDownload;

    public bool IsMetered { get; set; }

    public ModelNow Of(ModelOf model) => _now[model];

    /// <summary>One is another thing now.</summary>
    public void Set(ModelOf model, Func<ModelNow, ModelNow> change)
    {
        _now[model] = change(_now[model]);
        Changed?.Invoke();
    }

    public void Set(ModelOf model, GetState state, long done = 1L << 30, TimeSpan? left = null, long missing = 0) => Set(model, m => m with { Getting = new Getting(state, done, m.Bytes, 10_000_000, left, missing) });

    public void Arrive(ModelOf model) => Set(model, m => m with { IsHere = true, IsOurs = true, Getting = null });

    public string Folder { get; private set; } = "C:\\models";

    public long CanFreeUp { get; set; }

    public event Action? Changed;

    public void Get(ModelOf model, bool alsoMetered = false)
    {
        Asked.Add($"get {model}{(alsoMetered ? " anyway" : "")}");
        Set(model, GetState.Running, _now[model].Getting?.Done ?? 0);
    }

    /// <summary>What a folder says that doesn't have a model.</summary>
    public Dictionary<ModelOf, string> NotInFolder { get; } = [];

    public Task<string?> GetFromFolderAsync(ModelOf model, string folder)
    {
        Asked.Add($"get {model} from {folder}");
        if (NotInFolder.TryGetValue(model, out var why)) return Task.FromResult<string?>(why);
        Set(model, GetState.Running, 0);
        return Task.FromResult<string?>(null);
    }

    public void Pause(ModelOf model)
    {
        Asked.Add($"pause {model}");
        Set(model, m => m with { Getting = m.Getting! with { State = GetState.Paused, Left = null } });
    }

    public void SwitchTo(ModelOf model, bool alsoMetered = false) => Asked.Add($"switch to {model}");

    public Task<string?> RemoveAsync(ModelOf model)
    {
        Asked.Add($"remove {model}");
        if (WhyNotMoved is { } why) return Task.FromResult<string?>(why);
        Set(model, m => m with { IsHere = false, IsOurs = false });
        return Task.FromResult<string?>(null);
    }

    public string? WhyNotMoved { get; set; }

    public Task<string?> MoveAsync(string folder)
    {
        Asked.Add($"move {folder}");
        if (WhyNotMoved is null) Folder = folder;
        return Task.FromResult(WhyNotMoved);
    }

    public Task FreeUpAsync()
    {
        Asked.Add("free up");
        (CanFreeUp, _) = (0, 0);
        Changed?.Invoke();
        return Task.CompletedTask;
    }
}
