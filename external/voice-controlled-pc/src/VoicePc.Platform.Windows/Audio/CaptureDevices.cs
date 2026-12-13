using System.Runtime.Versioning;
using NAudio.CoreAudioApi;

namespace VoicePc.Platform.Windows.Audio;

/// <summary>A microphone endpoint.</summary>
public sealed record CaptureDeviceInfo(string Id, string Name, bool IsDefault, string State);

/// <summary>Lists capture endpoints (for settings and the console harness).</summary>
[SupportedOSPlatform("windows")]
public static class CaptureDevices
{
    public static IReadOnlyList<CaptureDeviceInfo> List()
    {
        using var enumerator = new MMDeviceEnumerator();
        string? defaultId = null;
        if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out var defaultDevice))
        {
            using (defaultDevice)
            {
                defaultId = defaultDevice.ID;
            }
        }
        var result = new List<CaptureDeviceInfo>();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active | DeviceState.Unplugged | DeviceState.Disabled);
        foreach (var device in devices)
        {
            using (device)
            {
                string name;
                try
                {
                    name = device.FriendlyName;
                }
                catch
                {
                    name = "(unnamed)";
                }
                result.Add(new CaptureDeviceInfo(device.ID, name, device.ID == defaultId, device.State.ToString()));
            }
        }
        return result;
    }
}
