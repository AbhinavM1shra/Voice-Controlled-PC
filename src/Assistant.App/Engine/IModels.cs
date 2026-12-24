namespace Assistant.App.Engine;

/// <summary>What has models of its own.</summary>
internal enum ModelOf
{
    Talking,
    LongerRequests,

    /// <summary>Longer requests with a smaller model: faster, and a little less accurate.</summary>
    LongerRequestsSmaller,

    FaceAndHands,
}

/// <summary>How getting a model is going.</summary>
internal enum GetState
{
    Paused,
    Running,

    /// <summary>It goes on by itself when the internet is back.</summary>
    NoInternet,

    /// <summary>The internet costs money or has a limit. It waits for another one, or for the user's yes.</summary>
    Metered,

    NoSpace,

    /// <summary>A file was not what it should be, and was not used.</summary>
    WrongFile,

    Failed,
}

/// <summary>Getting a model, at one moment.</summary>
/// <param name="Left">Null: not known yet.</param>
/// <param name="Missing">With <see cref="GetState.NoSpace"/>: how many bytes of room are missing.</param>
/// <param name="Says">What went wrong, when there is more to say than the state: which file it was.</param>
internal sealed record Getting(GetState State, long Done, long Total, double BytesPerSecond = 0, TimeSpan? Left = null, long Missing = 0, string? Says = null)
{
    public double Percent => Total == 0 ? 0 : 100.0 * Done / Total;
}

/// <summary>One model on this PC.</summary>
/// <param name="IsOurs">The app has downloaded it, so it can remove and move it. One that somebody has added by hand it doesn't touch.</param>
/// <param name="Bytes">How much it takes, or will take.</param>
/// <param name="Getting">Null: it isn't being downloaded.</param>
/// <param name="IsPartOfApp">It came with the app, and goes with it.</param>
internal sealed record ModelNow(bool IsHere, bool IsOurs, long Bytes, Getting? Getting, bool IsPartOfApp = false);

/// <summary>
/// The app's models: getting, removing and moving them. <see cref="RealModels"/> does it; the pretend one is for --pretend, the pictures and
/// the tests. Everything returns at once.
/// </summary>
internal interface IModels
{
    /// <summary>There is a place to download from. Not yet (24 Dec 2026): then what is missing is "Coming later".</summary>
    bool CanDownload { get; }

    /// <summary>The internet costs money or has a limit, as Windows knows it.</summary>
    bool IsMetered { get; }

    /// <summary>What it was at the last <see cref="Changed"/>.</summary>
    ModelNow Of(ModelOf model);

    /// <summary>Where downloads go.</summary>
    string Folder { get; }

    /// <summary>How much <see cref="FreeUpAsync"/> frees.</summary>
    long CanFreeUp { get; }

    /// <summary>Several times a second while something is downloaded. Raised on any thread.</summary>
    event Action? Changed;

    /// <param name="alsoMetered">Also when the internet costs money or has a limit.</param>
    void Get(ModelOf model, bool alsoMetered = false);

    /// <summary>
    /// Copies a model from a folder of the user's, for example on a USB stick, with the same checks. The folder stays as it is. Null: it has
    /// begun; or why not, for the user, with the name of the file.
    /// </summary>
    Task<string?> GetFromFolderAsync(ModelOf model, string folder);

    void Pause(ModelOf model);

    /// <summary>Gets the other version of longer requests; when it is there, the one before goes.</summary>
    void SwitchTo(ModelOf model, bool alsoMetered = false);

    /// <summary>Null: it is gone; or why not, for the user.</summary>
    Task<string?> RemoveAsync(ModelOf model);

    /// <summary>Moves what the app has downloaded. Null: done; or why not.</summary>
    Task<string?> MoveAsync(string folder);

    Task FreeUpAsync();
}
