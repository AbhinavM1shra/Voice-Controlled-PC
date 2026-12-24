using Velopack;

namespace Assistant.App.Engine;

/// <summary>
/// What the installer (Velopack) wants of the program at its very start: while it installs, updates or removes the app, it starts the program with
/// options of its own, which has to answer at once and end, without a window.
/// </summary>
internal static class Installer
{
    /// <summary>With these words an option of the installer begins.</summary>
    internal const string OptionStart = "--veloapp-";

    /// <summary>What an installed copy runs first. When the program was only started for the installer, it ends in there.</summary>
    public static VelopackApp Of(string[] args) => VelopackApp.Build().SetArgs(args)
        // Never by itself at the start: when the app is opened a second time, that would end the copy that runs.
        .SetAutoApplyOnStartup(false)
        .OnBeforeUninstallFastCallback(_ => RealRemoval.OnRemoved());

    public static bool IsForInstaller(string[] args) => args.Length > 0 && args[0].StartsWith(OptionStart, StringComparison.OrdinalIgnoreCase);
}
