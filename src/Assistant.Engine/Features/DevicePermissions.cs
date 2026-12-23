using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace Assistant.Voice;

/// <summary>What Windows says about a microphone or a camera, for this program.</summary>
public enum DevicePermission
{
    Allowed,

    /// <summary>Turned off in Windows Settings: the user can turn it on there.</summary>
    TurnedOff,

    /// <summary>The company that manages this PC does not allow it.</summary>
    BlockedByCompany,

    /// <summary>Windows gives no answer.</summary>
    Unknown,
}

/// <summary>Asks Windows whether the microphone and the camera may be used. It opens neither, and nobody is asked for anything.</summary>
public static class DevicePermissions
{
    public static DevicePermission Microphone => Ask("microphone", "LetAppsAccessMicrophone");

    public static DevicePermission Camera => Ask("webcam", "LetAppsAccessCamera");

    private static DevicePermission Ask(string device, string rule)
    {
        try
        {
            using var rules = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy");
            return Judge(AppCapability.Create(device).CheckAccess(), rules?.GetValue(rule) as int?);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return DevicePermission.Unknown;
        }
    }

    /// <param name="rule">The company's rule in Windows: 2 is "never", 1 "always"; null: there is none, and the user decides.</param>
    internal static DevicePermission Judge(AppCapabilityAccessStatus status, int? rule) => status switch
    {
        // Windows asks once, when it is used for the first time.
        AppCapabilityAccessStatus.Allowed or AppCapabilityAccessStatus.UserPromptRequired => DevicePermission.Allowed,
        AppCapabilityAccessStatus.DeniedByUser or AppCapabilityAccessStatus.DeniedBySystem => rule == 2 ? DevicePermission.BlockedByCompany : DevicePermission.TurnedOff,
        _ => DevicePermission.Unknown,
    };
}
