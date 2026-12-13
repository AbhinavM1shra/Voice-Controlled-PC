using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using VoicePc.Activation.Input;

namespace VoicePc.Platform.Windows.Input;

/// <summary>
/// Pauses the Sticky Keys (Shift five times) and Filter Keys (Right Shift held 8 s) keyboard shortcuts
/// while a Shift key is the talk key, and puts them back on <see cref="Dispose"/> or process exit.
/// </summary>
/// <remarks>
/// Follows Microsoft's "Disabling Shortcut Keys in Games": only the shortcut and its confirmation are
/// turned off, only when the feature itself is off, and the change is made with fWinIni = 0, so it
/// applies to this sign-in session only and never touches the user's saved settings. If the process
/// is killed before it can restore them, the shortcuts come back at the next sign-in.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class ShiftShortcutGuard : IDisposable
{
    private const uint SPI_GETFILTERKEYS = 0x0032;
    private const uint SPI_SETFILTERKEYS = 0x0033;
    private const uint SPI_GETSTICKYKEYS = 0x003A;
    private const uint SPI_SETSTICKYKEYS = 0x003B;

    private readonly uint? stickyOriginal;
    private readonly uint? filterOriginal;
    private int disposed;

    public ShiftShortcutGuard(int talkKey)
    {
        var (sticky, filter) = ShiftShortcuts.SetOffBy(talkKey);
        var warnings = new List<string>(2);
        if (sticky)
        {
            (stickyOriginal, string? warning) = PauseStickyKeys();
            if (warning is not null)
            {
                warnings.Add(warning);
            }
        }
        if (filter)
        {
            (filterOriginal, string? warning) = PauseFilterKeys();
            if (warning is not null)
            {
                warnings.Add(warning);
            }
        }
        Warning = warnings.Count > 0 ? string.Join(" ", warnings) : null;

        var paused = new List<string>(2);
        if (stickyOriginal is not null)
        {
            paused.Add("Sticky Keys (Shift five times)");
        }
        if (filterOriginal is not null)
        {
            paused.Add("Filter Keys (Right Shift held 8 s)");
        }
        if (paused.Count > 0)
        {
            Description = string.Join(" and ", paused);
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }
    }

    /// <summary>The shortcuts paused, for the console; null when none needed pausing (feature on, shortcut already off, or not a Shift key).</summary>
    public string? Description { get; }

    /// <summary>
    /// A shortcut that the talk key can still set off, and why (the feature is turned on, or Windows
    /// refused the change); null when there is none.
    /// </summary>
    public string? Warning { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        if (stickyOriginal is { } sticky)
        {
            RestoreStickyKeys(sticky);
        }
        if (filterOriginal is { } filter)
        {
            RestoreFilterKeys(filter);
        }
    }

    private void OnProcessExit(object? sender, EventArgs e) => Dispose();

    /// <summary>The original flags if the shortcut was paused (otherwise null), and a warning if it is still live.</summary>
    private static (uint? Original, string? Warning) PauseStickyKeys()
    {
        var sk = new STICKYKEYS { cbSize = (uint)sizeof(STICKYKEYS) };
        if (!SystemParametersInfoW(SPI_GETSTICKYKEYS, sk.cbSize, &sk, 0))
        {
            return (null, $"Sticky Keys settings could not be read (error {Marshal.GetLastPInvokeError()}); pressing Shift five times may bring up its prompt.");
        }
        uint original = sk.dwFlags;
        if ((original & ShiftShortcuts.FeatureOn) != 0)
        {
            return (null, "Sticky Keys is turned on, so Windows still handles Shift its own way; turn it off in Settings > Accessibility > Keyboard if you do not use it.");
        }
        uint paused = ShiftShortcuts.Paused(original);
        if (paused == original)
        {
            return (null, null); // shortcut already off
        }
        sk.dwFlags = paused;
        return SystemParametersInfoW(SPI_SETSTICKYKEYS, sk.cbSize, &sk, 0)
            ? (original, null)
            : (null, $"Windows refused to pause the Sticky Keys shortcut (error {Marshal.GetLastPInvokeError()}); pressing Shift five times may bring up its prompt.");
    }

    private static void RestoreStickyKeys(uint original)
    {
        var sk = new STICKYKEYS { cbSize = (uint)sizeof(STICKYKEYS) };
        if (!SystemParametersInfoW(SPI_GETSTICKYKEYS, sk.cbSize, &sk, 0))
        {
            return;
        }
        uint restored = ShiftShortcuts.Restored(sk.dwFlags, original);
        if (restored != sk.dwFlags)
        {
            sk.dwFlags = restored;
            SystemParametersInfoW(SPI_SETSTICKYKEYS, sk.cbSize, &sk, 0);
        }
    }

    private static (uint? Original, string? Warning) PauseFilterKeys()
    {
        var fk = new FILTERKEYS { cbSize = (uint)sizeof(FILTERKEYS) };
        if (!SystemParametersInfoW(SPI_GETFILTERKEYS, fk.cbSize, &fk, 0))
        {
            return (null, $"Filter Keys settings could not be read (error {Marshal.GetLastPInvokeError()}); holding Right Shift for 8 s may bring up its prompt.");
        }
        uint original = fk.dwFlags;
        if ((original & ShiftShortcuts.FeatureOn) != 0)
        {
            return (null, "Filter Keys is turned on, so its shortcut stays: holding Right Shift for 8 s brings up its prompt. " +
                          "Turn Filter Keys off in Settings > Accessibility > Keyboard, or use another talk key (--talk-key RightCtrl).");
        }
        uint paused = ShiftShortcuts.Paused(original);
        if (paused == original)
        {
            return (null, null); // shortcut already off
        }
        fk.dwFlags = paused;
        return SystemParametersInfoW(SPI_SETFILTERKEYS, fk.cbSize, &fk, 0)
            ? (original, null)
            : (null, $"Windows refused to pause the Filter Keys shortcut (error {Marshal.GetLastPInvokeError()}); holding Right Shift for 8 s may bring up its prompt.");
    }

    private static void RestoreFilterKeys(uint original)
    {
        var fk = new FILTERKEYS { cbSize = (uint)sizeof(FILTERKEYS) };
        if (!SystemParametersInfoW(SPI_GETFILTERKEYS, fk.cbSize, &fk, 0))
        {
            return;
        }
        uint restored = ShiftShortcuts.Restored(fk.dwFlags, original);
        if (restored != fk.dwFlags)
        {
            fk.dwFlags = restored;
            SystemParametersInfoW(SPI_SETFILTERKEYS, fk.cbSize, &fk, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STICKYKEYS
    {
        public uint cbSize;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILTERKEYS
    {
        public uint cbSize;
        public uint iWaitMSec;
        public uint iDelayMSec;
        public uint iRepeatMSec;
        public uint iBounceMSec;
        public uint dwFlags;
    }

    // fWinIni is always 0: no SPIF_UPDATEINIFILE, so nothing is written to the user profile.
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfoW(uint uiAction, uint uiParam, void* pvParam, uint fWinIni);
}
