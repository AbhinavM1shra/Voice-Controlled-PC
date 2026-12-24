using Velopack;
using Velopack.Locators;

namespace Assistant.App.Engine;

/// <summary>A version that can be got, or is here.</summary>
/// <param name="IsEarly">From the channel of those who try new versions early.</param>
/// <param name="Handle">Only for the one who made it.</param>
internal sealed record UpdatePackage(string Version, long Bytes, bool IsEarly, object? Handle = null);

/// <summary>The packages of the app, where they come from and where they are. <see cref="VelopackPackages"/> is the real one; the tests have another.</summary>
internal interface IUpdatePackages
{
    /// <summary>The newest one there that is newer than this version; null: there is none. It throws when there is no answer.</summary>
    Task<UpdatePackage?> FindAsync(bool early);

    Task GetAsync(UpdatePackage package, Action<int> percent, CancellationToken stop);

    /// <summary>The newest one that is on this PC and newer than this version.</summary>
    UpdatePackage? Here();

    /// <summary>The file with the version that runs; null: it is not there.</summary>
    string? FileOfThis(string version);

    /// <summary>Starts the installer. It waits until this program has ended, puts the package in its place and starts it with these options.</summary>
    /// <param name="file">This file, and not the version of <paramref name="package"/>.</param>
    void Install(UpdatePackage? package, string? file, IReadOnlyList<string> options);

    /// <summary>A few words of the developers, where the versions come from; null: there are none.</summary>
    string? ReadMessage();
}

/// <summary>Velopack.</summary>
/// <param name="place">An address or a folder.</param>
/// <param name="locator">Tests: another place than that of this program.</param>
internal sealed class VelopackPackages(string place, IVelopackLocator? locator = null) : IUpdatePackages
{
    /// <summary>The names of the channels, as scripts/make-setup.ps1 has them.</summary>
    internal const string Channel = "win", EarlyChannel = "beta";

    /// <summary>Next to the versions: { "id": "…", "title": "…", "text": "…" }.</summary>
    internal const string MessageName = "message.json";

    private bool IsFolder => !place.Contains("://", StringComparison.Ordinal);

    // Always one of the two by name: else it would be the channel of the version that runs, also when the user has turned "early" off.
    private UpdateManager Manager(bool early) => new(place, new UpdateOptions { ExplicitChannel = early ? EarlyChannel : Channel }, locator);

    public async Task<UpdatePackage?> FindAsync(bool early)
    {
        // Velopack takes a folder that is gone for one without news.
        if (IsFolder && !Directory.Exists(place)) throw new DirectoryNotFoundException("The folder with the versions is not there.");
        var found = await LookAsync(false).ConfigureAwait(false);
        if (!early) return found;
        try
        {
            // The newer one of both: a version that is finished is there for everybody.
            var other = await LookAsync(true).ConfigureAwait(false);
            return other is not null && (found is null || UpdateMemory.IsNewer(other.Version, found.Version)) ? other : found;
        }
        catch (Exception) when (found is not null)
        {
            return found;
        }
    }

    private async Task<UpdatePackage?> LookAsync(bool early) => await Manager(early).CheckForUpdatesAsync().ConfigureAwait(false) is { } update
        ? new UpdatePackage(update.TargetFullRelease.Version.ToNormalizedString(), update.TargetFullRelease.Size, early, update) : null;

    public Task GetAsync(UpdatePackage package, Action<int> percent, CancellationToken stop) => Manager(package.IsEarly).DownloadUpdatesAsync((UpdateInfo)package.Handle!, percent, stop);

    public UpdatePackage? Here() => Manager(false).UpdatePendingRestart is { } asset ? new UpdatePackage(asset.Version.ToNormalizedString(), asset.Size, false, asset) : null;

    public string? FileOfThis(string version)
    {
        var where = locator ?? VelopackLocator.Current;
        return where.PackagesDir is { } folder && where.GetLocalPackages().FirstOrDefault(p => p.Type == VelopackAssetType.Full && p.Version.ToNormalizedString() == version) is { } own
            && Path.Combine(folder, own.FileName) is var file && File.Exists(file) ? file : null;
    }

    public void Install(UpdatePackage? package, string? file, IReadOnlyList<string> options)
    {
        var asset = package?.Handle switch
        {
            VelopackAsset here => here,
            UpdateInfo update => update.TargetFullRelease,
            // The whole path in place of the name: it is not in the installer's folder.
            _ => VelopackAsset.FromNupkgNoChecksum(file!) with { FileName = file! },
        };
        Manager(false).WaitExitThenApplyUpdates(asset, silent: false, restart: true, [.. options]);
    }

    public string? ReadMessage() => IsFolder && Path.Combine(place, MessageName) is var file && File.Exists(file) ? File.ReadAllText(file) : null;
}
