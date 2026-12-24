using System.ComponentModel;
using System.Diagnostics;
using Assistant.Voice;
using Velopack.Locators;

namespace Assistant.App.Engine;

/// <summary>Removing the app from this PC.</summary>
internal interface IRemoval
{
    /// <summary>The installer has put this copy here, and can take it away again.</summary>
    bool CanRemove { get; }

    /// <summary>The user wants it. The app ends first.</summary>
    /// <param name="keepsUser">Their words and settings stay for the next time.</param>
    void Ask(bool keepsUser);

    /// <summary>Raised on the thread of <see cref="Ask"/>.</summary>
    event Action<bool>? Asked;

    /// <summary>The app is about to end, and nothing of it runs any more: the installer removes it now. False: it can't be started.</summary>
    bool Begin(bool keepsUser);
}

/// <summary>A copy that nobody has installed.</summary>
internal sealed class NoRemoval : IRemoval
{
    public bool CanRemove => false;

    public void Ask(bool keepsUser)
    {
    }

    public event Action<bool>? Asked
    {
        add { }
        remove { }
    }

    public bool Begin(bool keepsUser) => false;
}

/// <summary>
/// The installer (Velopack's Update.exe) does it. It starts the app once more with "--veloapp-uninstall", and there <see cref="OnRemoved"/> ends what
/// still runs and deletes what the app has kept: the same way from here and from Windows Settings.
/// </summary>
/// <param name="installer">Update.exe; null: this copy was not installed.</param>
/// <param name="removal">Deletes from a fixed list of folders, and nothing else.</param>
/// <param name="start">Starts a program with these options.</param>
internal sealed class RealRemoval(string? installer, Removal removal, Action<string, string[]>? start = null) : IRemoval
{
    /// <summary>Velopack ends this step after 30 seconds, whatever it is doing.</summary>
    internal static readonly TimeSpan ForTheApp = TimeSpan.FromSeconds(11), ForDeleting = TimeSpan.FromSeconds(15);

    public bool CanRemove => installer is not null;

    public void Ask(bool keepsUser) => Asked?.Invoke(keepsUser);

    public event Action<bool>? Asked;

    public bool Begin(bool keepsUser)
    {
        try
        {
            if (keepsUser) removal.KeepUser();
            else removal.ForgetToKeep();
            (start ?? Start)(installer!, ["uninstall"]);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            removal.ForgetToKeep();
            return false;
        }
    }

    private static void Start(string program, string[] options)
    {
        using var _ = Process.Start(new ProcessStartInfo(program, options) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() }); // not in a folder that is going to be deleted
    }

    public static IRemoval OfThisCopy()
    {
        if (!OwnPlaces.IsInstalled || !IsInstalledAs(AppInfo.Id)) return new NoRemoval();
        return new RealRemoval(VelopackLocator.Current.UpdateExePath, Removal.OfThisUser(AppInfo.Id));
    }

    // Velopack runs that step in any copy that is started with its option, also in one that lies somewhere else.
    private static bool IsInstalledAs(string id) => VelopackLocator.IsCurrentSet && VelopackLocator.Current is { AppId: { } app, RootAppDir: { } root, UpdateExePath: { } update } && File.Exists(update)
        && IsOurPlace(id, app, root, AppFolders.Local);

    internal static bool IsOurPlace(string id, string app, string root, string local) => app == id && string.Equals(Path.GetFullPath(root).TrimEnd('\\'), Path.Combine(local, id), StringComparison.OrdinalIgnoreCase);

    /// <summary>The installer is removing the app: there is half a minute, and no window.</summary>
    public static void OnRemoved()
    {
        if (!OwnPlaces.IsInstalled || !IsInstalledAs(AppInfo.Id)) return;
        Remove(() => EndOthers(AppInfo.Id, VelopackLocator.Current.RootAppDir!), StartWithWindows.OfThisProgram(AppInfo.Id), Removal.OfThisUser(AppInfo.Id));
    }

    /// <summary>The order: the app that runs, with its model server and the camera; the line in Windows' list; and then the files.</summary>
    internal static void Remove(Action endOthers, StartWithWindows start, Removal removal)
    {
        endOthers();
        start.Set(false);
        removal.Delete(ForDeleting);
    }

    private static void EndOthers(string id, string root)
    {
        if (QuitSignal.Ask(id, ForTheApp)) return;
        // It doesn't answer. Only programs from the folder that is being removed; Windows ends the model server with the app.
        foreach (var other in Process.GetProcesses())
        {
            using (other)
            {
                try
                {
                    if (other.Id != Environment.ProcessId && other.MainModule?.FileName is { } file && file.StartsWith(Path.Combine(root, "current") + '\\', StringComparison.OrdinalIgnoreCase)) other.Kill(entireProcessTree: true);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Not ours to look at, or gone already.
                }
            }
        }
    }
}
