using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace Assistant.Voice;

/// <summary>What there is in a PC, as far as the app's features need it. It holds no name of a person, a device or a folder.</summary>
/// <param name="Windows">"Windows 11".</param>
/// <param name="Build">Windows' build: 26100.</param>
/// <param name="Architecture">"X64" or "Arm64".</param>
/// <param name="MemoryGb">What is built in, in whole gigabytes.</param>
/// <param name="FreeGb">On the drive where the models go.</param>
/// <param name="Graphics">Its names, or empty.</param>
/// <param name="AiChip">The NPU's name; null: there is none.</param>
public sealed record PcFacts(string Windows, int Build, string Architecture, string Processor, int MemoryGb, double FreeGb, IReadOnlyList<string> Graphics, string? AiChip, int Microphones, int Cameras)
{
    /// <summary>Intel's graphics that OpenVINO can use: everything since 2015, which is after "HD Graphics 4600".</summary>
    public string? IntelGraphics => Graphics.FirstOrDefault(name => name.Contains("Intel", StringComparison.OrdinalIgnoreCase)
        && !Regex.IsMatch(name, @"\bHD Graphics(\s*(Family)?\s*$|\s+[P]?[2-4]\d{3}\b)", RegexOptions.IgnoreCase) && !name.Contains("GMA", StringComparison.OrdinalIgnoreCase));

    /// <summary>Intel's own AI chip, which OpenVINO can use, too.</summary>
    public string? IntelAiChip => AiChip is { } chip && (chip.Contains("Intel", StringComparison.OrdinalIgnoreCase) || chip.Contains("AI Boost", StringComparison.OrdinalIgnoreCase)) ? chip : null;

    /// <summary>
    /// Looks at this PC. It takes one or two seconds, and opens neither the microphone nor the camera. What can't be found out is
    /// zero or empty.
    /// </summary>
    /// <param name="models">A folder on the drive where the models go.</param>
    public static async Task<PcFacts> ReadAsync(string models)
    {
        var cameras = CountCamerasAsync();
        var (graphics, chip) = await Task.Run(() => (Names("SELECT Name FROM Win32_VideoController"), Names("SELECT Name FROM Win32_PnPEntity WHERE PNPClass='ComputeAccelerator'").FirstOrDefault())).ConfigureAwait(false);
        var build = Environment.OSVersion.Version.Build;
        return new PcFacts(build >= 22000 ? "Windows 11" : "Windows 10", build, RuntimeInformation.OSArchitecture.ToString(), ProcessorName(), Memory(), Free(models), graphics, chip, CountMicrophones(), await cameras.ConfigureAwait(false));
    }

    private static List<string> Names(string query)
    {
        try
        {
            using var found = new ManagementObjectSearcher(query);
            using var all = found.Get();
            var names = new List<string>();
            foreach (var each in all)
            {
                using (each) names.Add(Clean(each["Name"] as string));
            }
            return [.. names.Where(n => n.Length > 0)];
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string ProcessorName()
    {
        try
        {
            return Clean(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string);
        }
        catch (Exception e) when (e is IOException or System.Security.SecurityException)
        {
            return "";
        }
    }

    /// <summary>"Intel(R) Core(TM) Ultra 7 258V" is "Intel Core Ultra 7 258V".</summary>
    internal static string Clean(string? name) => Regex.Replace((name ?? "").Replace("(R)", "", StringComparison.OrdinalIgnoreCase).Replace("(TM)", "", StringComparison.OrdinalIgnoreCase), @"\s+", " ").Trim();

    // Windows keeps some for the graphics: 31.6 of 32.
    private static int Memory() => GetPhysicallyInstalledSystemMemory(out var kilobytes) ? (int)Math.Round(kilobytes / 1048576.0) : (int)Math.Ceiling(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (double)(1L << 30));

    internal static double Free(string folder)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } drive ? new DriveInfo(drive).AvailableFreeSpace / (double)(1L << 30) : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static int CountMicrophones()
    {
        try
        {
            using var windows = new MMDeviceEnumerator();
            return windows.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Count;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            return 0;
        }
    }

    private static async Task<int> CountCamerasAsync() => (await WindowsCameras.ReadAsync().ConfigureAwait(false)).Count;

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out long kilobytes);
}
