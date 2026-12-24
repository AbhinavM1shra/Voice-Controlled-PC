namespace Assistant.App.Engine;

/// <summary>Where new versions of the app come from. This is the only place for an address.</summary>
internal static class UpdatePlace
{
    /// <summary>The address of our own versions, "https://…"; null: there is none yet, so the page Updates says "Coming later" and nothing is ever asked.</summary>
    public static string? Ours => null;

    /// <summary>For tests, the app also takes a folder on this PC (--updates-from), and nothing else: no address, and no other PC.</summary>
    public static bool IsFolderHere(string folder)
    {
        try
        {
            return Path.IsPathFullyQualified(folder) && !folder.StartsWith(@"\\", StringComparison.Ordinal) && !folder.StartsWith("//", StringComparison.Ordinal)
                && Directory.Exists(folder) && new DriveInfo(Path.GetPathRoot(folder)!).DriveType != DriveType.Network;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>What the user wants with new versions.</summary>
/// <param name="ByThemselves">Gets them quietly, and installs them when the app starts the next time.</param>
/// <param name="EveryHours">How often it looks, besides each start.</param>
/// <param name="Early">Also versions that are only being tried.</param>
/// <param name="MayAsk">False: it never looks, and "Check now" doesn't either.</param>
/// <param name="AsksWhenMetered">With internet that has a limit it only says that there is one.</param>
internal sealed record UpdateWishes(bool ByThemselves = true, int EveryHours = 6, bool Early = false, bool MayAsk = true, bool AsksWhenMetered = true)
{
    /// <summary>What <see cref="EveryHours"/> can be.</summary>
    public static IReadOnlyList<int> Choices { get; } = [6, 24, 168];
}

internal enum UpdateState
{
    /// <summary>It has not looked yet.</summary>
    Unknown,
    Looking,
    UpToDate,

    /// <summary>There is one, and the user has to say that it should be got.</summary>
    There,
    Getting,

    /// <summary>It is here, and is installed at the next start.</summary>
    Ready,

    /// <summary>The user has asked, and there was no answer.</summary>
    NoAnswer,
}

/// <summary>New versions, at one moment.</summary>
/// <param name="Version">The new one.</param>
/// <param name="Percent">With <see cref="UpdateState.Getting"/>.</param>
/// <param name="Looked">When there was an answer the last time.</param>
internal sealed record UpdateNow(UpdateState State = UpdateState.Unknown, string Version = "", int Percent = 0, DateTimeOffset? Looked = null);

/// <summary>Something in a version that is new for the user.</summary>
internal sealed record News(string Title, string Help);

/// <summary>A few words from the developers, for the status bar.</summary>
internal sealed record DeveloperMessage(string Id, string Title, string Text);

/// <summary>
/// New versions of the app. <see cref="RealUpdates"/> does it, with Velopack behind it; <see cref="NoUpdates"/> is for a copy that is not installed,
/// for --pretend and the pictures. Nothing here ever restarts the app: only the user does, or the next start.
/// </summary>
internal interface IUpdates
{
    /// <summary>There is a place where new versions come from, and this copy can be updated.</summary>
    bool CanUpdate { get; }

    UpdateNow Now { get; }

    /// <summary><see cref="Now"/> or <see cref="Message"/> is another one. Raised on any thread.</summary>
    event Action? Changed;

    void Use(UpdateWishes wishes);

    /// <summary>The user wants to know now, and is told also when there is no answer.</summary>
    Task CheckAsync();

    /// <summary>Gets the version that is there.</summary>
    Task GetAsync();

    /// <summary>Call it about once a minute: it looks when it is time to.</summary>
    Task TickAsync();

    /// <summary>"Restart now". The app does it as soon as nothing is being typed, done or asked.</summary>
    void AskRestart();

    /// <summary>Raised on the thread of <see cref="AskRestart"/>.</summary>
    event Action? RestartAsked;

    /// <summary>One has been ready for three days. True once for each version.</summary>
    bool AsksToRestart();

    /// <summary>The app is about to end, and nothing of it runs any more. The new version is installed when it has ended, and starts. False: it can't be.</summary>
    bool InstallNow();

    /// <summary>Starts this version again, when <see cref="InstallNow"/> could not do it: the user wanted a restart, and not an end.</summary>
    void StartAgain();

    /// <summary>This version runs for the first time, after an older one: what is new in it; null: not so, or it was shown.</summary>
    IReadOnlyList<News>? WhatsNew { get; }

    /// <summary>The version that didn't start, so that this one was put back; null: not so, or it was shown.</summary>
    string? WentBackFrom { get; }

    /// <summary>The user has seen <see cref="WhatsNew"/> and <see cref="WentBackFrom"/>.</summary>
    void Seen();

    /// <summary>Null: there is none, or it was read.</summary>
    DeveloperMessage? Message { get; }

    void ReadMessage();

    /// <summary>The app is there and works: this start was a good one.</summary>
    void Started();

    /// <summary>Done when what the next start has to know is on the disk.</summary>
    Task Saved { get; }
}

/// <summary>Never a new version.</summary>
internal sealed class NoUpdates : IUpdates
{
    public bool CanUpdate => false;

    public UpdateNow Now { get; } = new();

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public void Use(UpdateWishes wishes)
    {
    }

    public Task CheckAsync() => Task.CompletedTask;

    public Task GetAsync() => Task.CompletedTask;

    public Task TickAsync() => Task.CompletedTask;

    public void AskRestart()
    {
    }

    public event Action? RestartAsked
    {
        add { }
        remove { }
    }

    public bool AsksToRestart() => false;

    public void StartAgain()
    {
    }

    public bool InstallNow() => false;

    public IReadOnlyList<News>? WhatsNew => null;

    public string? WentBackFrom => null;

    public void Seen()
    {
    }

    public DeveloperMessage? Message => null;

    public void ReadMessage()
    {
    }

    public void Started()
    {
    }

    public Task Saved => Task.CompletedTask;
}
