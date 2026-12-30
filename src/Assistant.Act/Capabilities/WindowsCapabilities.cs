using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using Assistant.Act.Platform;
using Microsoft.Win32;

namespace Assistant.Act.Capabilities;

/// <summary>
/// The capabilities on this computer (Phase 2, 10 Dec 2026), all in-process: Core Audio for volume
/// and mute, WMI (System.Management) for the built-in screen's brightness, the Personalize registry
/// values for dark mode, and the media keys. Wi-Fi and Bluetooth radios are left out: the WinRT
/// Radios API needs a Windows SDK target framework, which these projects do not use.
/// </summary>
public static class WindowsCapabilities
{
    public static CapabilityRegistry Create(IInput input) => new(
    [
        new VolumeCapability(),
        new MuteCapability(),
        new BrightnessCapability(),
        new DarkModeCapability(),
        new MediaCapability(input),
        new BatteryCapability(),
        new ClockCapability("time", "The time now (read only).", "what time is it", now => now.ToString("h:mm tt", CultureInfo.InvariantCulture)),
        new ClockCapability("date", "Today's date (read only).", "what day is it", now => now.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture)),
    ]);
}

public sealed class VolumeCapability : ISystemCapability
{
    public CapabilityInfo Info { get; } = new("volume", "The speakers' master volume, 0-100 percent.",
        ["set the volume to 50", "volume to 30 percent", "turn it up a bit", "make it quieter"], CapabilityKind.Percent);

    public SystemValue? Read() => CoreAudio.TryRead() is { } r ? SystemValue.Of((int)Math.Round(r.Level * 100)) : null;

    public void Set(SystemValue value)
    {
        if (value.Percent is { } p) CoreAudio.SetLevel(p / 100f);
    }

    public void Lower(SystemValue value)
    {
        if (value.Percent is { } p) CoreAudio.SetLevel(p / 100f, heard: false);
    }
}

public sealed class MuteCapability : ISystemCapability
{
    public CapabilityInfo Info { get; } = new("mute", "Whether the speakers are muted: on (muted) or off.",
        ["mute", "unmute the sound", "turn the sound back on"], CapabilityKind.OnOff);

    public SystemValue? Read() => CoreAudio.TryRead() is { } r ? SystemValue.Of(r.Muted) : null;

    public void Set(SystemValue value)
    {
        if (value.On is { } on) CoreAudio.SetMute(on);
    }
}

public sealed class BrightnessCapability : ISystemCapability
{
    public CapabilityInfo Info { get; } = new("brightness", "The built-in screen's brightness, 0-100 percent (laptops; not external monitors).",
        ["brightness to 70", "make the screen dimmer", "brightness up"], CapabilityKind.Percent);

    public SystemValue? Read()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (var o in searcher.Get())
            {
                using (o) return SystemValue.Of(Convert.ToInt32(o["CurrentBrightness"], System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    public void Set(SystemValue value)
    {
        if (value.Percent is not { } p) return;
        using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
        foreach (var o in searcher.Get())
        {
            using var method = (ManagementObject)o;
            method.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)Math.Clamp(p, 0, 100)]);
            return;
        }
        throw new InvalidOperationException("this screen has no WMI brightness");
    }
}

public sealed class DarkModeCapability : ISystemCapability
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public CapabilityInfo Info { get; } = new("dark_mode", "Windows dark mode for apps and the system: on or off.",
        ["turn on dark mode", "switch to light mode", "dark mode off"], CapabilityKind.OnOff);

    public SystemValue? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue("AppsUseLightTheme") is int light ? SystemValue.Of(light == 0) : null;
    }

    public void Set(SystemValue value)
    {
        if (value.On is not { } dark) return;
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
        {
            key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        }
        // Apps and the taskbar repaint on this broadcast. It waits up to a second for every window, so nobody waits for it: with a few slow windows the
        // step took too long, and "the app doesn't answer" was said about a dark mode that was on (29 Dec 2026).
        _ = Task.Run(() => SendMessageTimeout(0xFFFF /* HWND_BROADCAST */, 0x001A /* WM_SETTINGCHANGE */, 0, "ImmersiveColorSet", 0x0002 /* SMTO_ABORTIFHUNG */, 1000, out _));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeoutMs, out nint result);
}

/// <summary>The media keys: play_pause, next, previous. What is playing is not read (no cheap API without WinRT).</summary>
public sealed class MediaCapability(IInput input) : ISystemCapability
{
    public CapabilityInfo Info { get; } = new("media", "The media player: play_pause, next or previous track.",
        ["pause the music", "next song", "play the previous track"], CapabilityKind.Action, Choices: ["play_pause", "next", "previous"]);

    public SystemValue? Read() => null;

    public void Set(SystemValue value)
    {
        switch (value.Choice)
        {
            case "play_pause": input.Press(Key.MediaPlayPause); break;
            case "next": input.Press(Key.MediaNext); break;
            case "previous": input.Press(Key.MediaPrevious); break;
        }
    }
}

/// <summary>
/// 29 Dec 2026: how full the battery is and whether it charges. "How much battery is left" came to nothing: the model answered
/// "read battery", and there was no such thing to read.
/// </summary>
public sealed class BatteryCapability(Func<BatteryCapability.PowerStatus?>? read = null) : ISystemCapability
{
    /// <param name="Percent">Null: Windows does not know it.</param>
    /// <param name="PluggedIn">On mains power.</param>
    /// <param name="Charging">The battery gets fuller.</param>
    public sealed record PowerStatus(int? Percent, bool PluggedIn, bool Charging);

    private readonly Func<PowerStatus?> _read = read ?? Now;

    public CapabilityInfo Info { get; } = new("battery", "How full the battery is, and whether it is charging (read only).",
        ["how much battery is left", "is my laptop charging"], CapabilityKind.Words);

    public SystemValue? Read() => _read() is not { } status ? null
        : new SystemValue(Choice: string.Join(", ", new[]
        {
            status.Percent is { } p ? $"{p}%" : null,
            status.Charging ? "charging" : status.PluggedIn ? "plugged in" : "not charging",
        }.OfType<string>()));

    public void Set(SystemValue value) => throw new InvalidOperationException("the battery can only be read");

    /// <summary>Null on a PC without a battery.</summary>
    private static PowerStatus? Now()
    {
        const byte NoBattery = 128, Unknown = 255, IsCharging = 8;
        if (!GetSystemPowerStatus(out var s) || s.BatteryFlag == Unknown || (s.BatteryFlag & NoBattery) != 0) return null;
        return new PowerStatus(s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : null, s.AcLineStatus == 1, (s.BatteryFlag & IsCharging) != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}

/// <summary>29 Dec 2026: the time and the date, written the way Windows is set to.</summary>
public sealed class ClockCapability(string name, string description, string example, Func<DateTime, string> write, Func<DateTime>? now = null) : ISystemCapability
{
    public CapabilityInfo Info { get; } = new(name, description, [example], CapabilityKind.Words);

    public SystemValue? Read() => new(Choice: write((now ?? (() => DateTime.Now))()));

    public void Set(SystemValue value) => throw new InvalidOperationException($"the {name} can only be read");
}

/// <summary>The default playback device's IAudioEndpointVolume.</summary>
internal static class CoreAudio
{
    public static (float Level, bool Muted)? TryRead()
    {
        try
        {
            return Use(e =>
            {
                Check(e.GetMasterVolumeLevelScalar(out var level));
                Check(e.GetMute(out var muted));
                return (level, muted);
            });
        }
        catch (COMException)
        {
            return null; // no playback device
        }
    }

    public static void SetLevel(float level, bool heard = true) => Use(e =>
    {
        var context = Guid.Empty;
        Check(e.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context));
        if (heard && level > 0) Check(e.SetMute(false, ref context)); // "volume to 50" while muted: it should be heard
        return 0;
    });

    public static void SetMute(bool muted) => Use(e =>
    {
        var context = Guid.Empty;
        Check(e.SetMute(muted, ref context));
        return 0;
    });

    private static T Use<T>(Func<IAudioEndpointVolume, T> call)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            Check(enumerator.GetDefaultAudioEndpoint(0, 1, out var device));
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                Check(device.Activate(ref iid, 23, 0, out var volume));
                var endpoint = (IAudioEndpointVolume)volume;
                try
                {
                    return call(endpoint);
                }
                finally
                {
                    Marshal.ReleaseComObject(endpoint);
                }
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
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint notify);
        [PreserveSig] int UnregisterControlChangeNotify(nint notify);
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
