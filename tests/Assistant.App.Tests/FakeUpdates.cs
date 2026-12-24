using Assistant.App.Engine;

namespace Assistant.App.Tests;

/// <summary>New versions that are what a test says they are, and remember what was asked of them. No installer is ever started.</summary>
internal sealed class FakeUpdates(bool canUpdate = true) : IUpdates
{
    private UpdateNow _now = new();

    public bool CanUpdate => canUpdate;

    public List<string> Asked { get; } = [];

    public UpdateNow Now
    {
        get => _now;
        set
        {
            _now = value;
            Changed?.Invoke();
        }
    }

    public event Action? Changed;

    public UpdateWishes? Wishes { get; private set; }

    public void Use(UpdateWishes wishes) => Wishes = wishes;

    /// <summary>What "Check now" finds.</summary>
    public UpdateNow Finds { get; set; } = new(UpdateState.UpToDate);

    public Task CheckAsync()
    {
        Asked.Add("check");
        Now = Finds;
        return Task.CompletedTask;
    }

    public Task GetAsync()
    {
        Asked.Add("get");
        Now = Now with { State = UpdateState.Ready };
        return Task.CompletedTask;
    }

    public Task TickAsync()
    {
        Asked.Add("tick");
        return Task.CompletedTask;
    }

    public void AskRestart() => RestartAsked?.Invoke();

    public event Action? RestartAsked;

    public bool HasWaited { get; set; }

    public bool AsksToRestart() => HasWaited && !(HasWaited = false);

    public bool Installs { get; set; } = true;

    public bool InstallNow()
    {
        Asked.Add("install");
        return Installs;
    }

    public void StartAgain() => Asked.Add("start again");

    public IReadOnlyList<News>? WhatsNew { get; set; }

    public string? WentBackFrom { get; set; }

    public void Seen()
    {
        Asked.Add("seen");
        (WhatsNew, WentBackFrom) = (null, null);
    }

    public DeveloperMessage? Message { get; set; }

    public void ReadMessage()
    {
        Message = null;
        Changed?.Invoke();
    }

    public void Started() => Asked.Add("started");

    public Task Saved => Task.CompletedTask;
}
