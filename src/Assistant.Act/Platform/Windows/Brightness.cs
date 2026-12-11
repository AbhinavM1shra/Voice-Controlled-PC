using System.ComponentModel;
using System.Diagnostics;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The built-in screen's brightness (field run 10 Dec 2026: "increase brightness" had no way to
/// run). Windows has no brightness key; laptops change it through WMI (WmiMonitorBrightnessMethods),
/// asked here through PowerShell so the project needs no WMI package. An external monitor has no
/// WMI brightness: then nothing changes and this throws, so the press reports failed.
/// </summary>
internal static class Brightness
{
    /// <summary>Percent per press of brightness_up / brightness_down.</summary>
    public const int StepPercent = 10;

    /// <summary>+10 or -10 for a chord that is one brightness key, else null.</summary>
    public static int? Step(IReadOnlyList<Key> chord) =>
        chord.Count != 1 ? null
        : chord[0] == Key.BrightnessUp ? StepPercent
        : chord[0] == Key.BrightnessDown ? -StepPercent
        : null;

    /// <summary>Changes the brightness by <paramref name="percent"/> (clamped to 0-100).</summary>
    public static void Change(int percent)
    {
        var script =
            "$m = Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness -ErrorAction Stop | Select-Object -First 1; " +
            $"$n = [Math]::Max(0, [Math]::Min(100, [int]$m.CurrentBrightness + ({percent}))); " +
            "$s = Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods -ErrorAction Stop | Select-Object -First 1; " +
            "Invoke-CimMethod -InputObject $s -MethodName WmiSetBrightness -Arguments @{ Timeout = 1; Brightness = [byte]$n } -ErrorAction Stop | Out-Null";
        using var process = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", script },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        }) ?? throw new Win32Exception("powershell did not start");
        if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
        {
            process.Kill();
            throw new TimeoutException("brightness: WMI did not answer in 10 s");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"brightness: this screen has no WMI brightness ({process.StandardError.ReadToEnd().Trim().Split('\n')[0]})");
    }
}
