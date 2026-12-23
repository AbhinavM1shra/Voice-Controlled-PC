using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>What Windows really says.</summary>
internal sealed class RealPermissions : IPermissions
{
    public Task<Permissions> LookAsync() => Task.Run(() => new Permissions(Of(DevicePermissions.Microphone), Of(DevicePermissions.Camera), Environment.IsPrivilegedProcess));

    private static Permission Of(DevicePermission permission) => permission switch
    {
        DevicePermission.Allowed => Permission.Allowed,
        DevicePermission.TurnedOff => Permission.TurnedOff,
        DevicePermission.BlockedByCompany => Permission.BlockedByCompany,
        _ => Permission.Unknown,
    };
}
