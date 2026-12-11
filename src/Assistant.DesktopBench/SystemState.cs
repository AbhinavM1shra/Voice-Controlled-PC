using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Assistant.DesktopBench;

/// <summary>
/// The default playback device's master volume and mute, read through Core Audio
/// (IAudioEndpointVolume). The bench only writes them to put back what it saved before the run,
/// and for a case's setup ("volume 30"); every check is a read.
/// </summary>
public static class MasterVolume
{
    public static (float Level, bool Muted) Read()
    {
        var endpoint = Endpoint();
        try
        {
            Check(endpoint.GetMasterVolumeLevelScalar(out var level));
            Check(endpoint.GetMute(out var muted));
            return (level, muted);
        }
        finally
        {
            Marshal.ReleaseComObject(endpoint);
        }
    }

    public static void Set(float level, bool muted)
    {
        var endpoint = Endpoint();
        try
        {
            var context = Guid.Empty;
            Check(endpoint.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context));
            Check(endpoint.SetMute(muted, ref context));
        }
        finally
        {
            Marshal.ReleaseComObject(endpoint);
        }
    }

    private static IAudioEndpointVolume Endpoint()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            Check(enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device));
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                Check(device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var volume));
                return (IAudioEndpointVolume)volume;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

/// <summary>
/// The built-in screen's brightness (WmiMonitorBrightness), through PowerShell like Block 10's
/// own brightness keys, so the bench needs no WMI package. Null when the screen has none.
/// </summary>
public static class ScreenBrightness
{
    public static int? Read()
    {
        var output = Run("(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness -ErrorAction Stop | Select-Object -First 1).CurrentBrightness");
        return int.TryParse(output?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>
    /// 11 Dec: the overnight runs saved brightness 0 (it had been 95): Windows had dimmed the idle
    /// screen and CurrentBrightness reads the dimmed level, which the bench then "put back". Keeps
    /// the display awake for the run (it is not dimmed while the bench reads and sets brightness),
    /// lets an idle dim lift, then reads. <see cref="Release"/> at the end.
    /// </summary>
    public static int? ReadAwake()
    {
        SetThreadExecutionState(EsContinuous | EsDisplayRequired);
        Thread.Sleep(2000);
        return Read();
    }

    /// <summary>Lets Windows dim and turn off the display again.</summary>
    public static void Release() => SetThreadExecutionState(EsContinuous);

    private const uint EsContinuous = 0x80000000;
    private const uint EsDisplayRequired = 0x00000002;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    public static void Set(int percent) =>
        Run("$s = Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods -ErrorAction Stop | Select-Object -First 1; " +
            $"Invoke-CimMethod -InputObject $s -MethodName WmiSetBrightness -Arguments @{{ Timeout = 1; Brightness = [byte]{Math.Clamp(percent, 0, 100)} }} -ErrorAction Stop | Out-Null");

    private static string? Run(string script)
    {
        using var process = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", script },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        });
        if (process is null) return null;
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
        {
            process.Kill();
            return null;
        }
        return process.ExitCode == 0 ? output : null;
    }
}

/// <summary>
/// Windows dark mode (Phase 2): the two Personalize values, read straight from the registry. The
/// bench writes them only for a case's setup and to put back what it saved; both values are saved
/// and put back separately (apps and the taskbar can differ).
/// </summary>
public static class DarkMode
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>(AppsUseLightTheme, SystemUsesLightTheme), 1 light, 0 dark; null when missing.</summary>
    public static (int? Apps, int? System) Read()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
        return (key?.GetValue("AppsUseLightTheme") as int?, key?.GetValue("SystemUsesLightTheme") as int?);
    }

    public static bool? IsOn() => Read().Apps is int apps ? apps == 0 : null;

    public static void Set(int? apps, int? system)
    {
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key))
        {
            if (apps is int a) key.SetValue("AppsUseLightTheme", a, Microsoft.Win32.RegistryValueKind.DWord);
            if (system is int s) key.SetValue("SystemUsesLightTheme", s, Microsoft.Win32.RegistryValueKind.DWord);
        }
        SendMessageTimeout(0xFFFF, 0x001A, 0, "ImmersiveColorSet", 0x0002, 1000, out _);
    }

    public static void Set(bool on) => Set(on ? 0 : 1, on ? 0 : 1);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeoutMs, out nint result);
}

/// <summary>
/// Night light (Phase 3 bench, 10 Dec 2026): read from the CloudStore blob Windows keeps it in
/// (byte 18 is 0x15 while it is on). The bench saves the blob before the run and writes it back
/// after, if a case left it changed.
/// </summary>
public static class NightLight
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    public static byte[]? Read()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue("Data") as byte[];
    }

    /// <summary>A short blob (13 bytes) is the state of a machine where night light was never turned on: off.</summary>
    public static bool? IsOn() => Read() is { } data ? data.Length > 18 && data[18] == 0x15 : null;

    public static void Write(byte[] data)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key, writable: true);
        key?.SetValue("Data", data, Microsoft.Win32.RegistryValueKind.Binary);
    }
}
