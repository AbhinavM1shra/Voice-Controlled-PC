namespace Assistant.App.Engine;

/// <summary>What Windows says about something that the app wants to use.</summary>
internal enum Permission
{
    Allowed,

    /// <summary>Turned off in Windows Settings.</summary>
    TurnedOff,

    BlockedByCompany,

    /// <summary>Windows gives no answer, or has not been asked yet.</summary>
    Unknown,
}

/// <param name="IsAdministrator">The app runs as administrator, so it can also use the windows of programs that do.</param>
internal sealed record Permissions(Permission Microphone, Permission Camera, bool IsAdministrator = false);

/// <summary>What this PC lets the app do. Looking opens neither the microphone nor the camera.</summary>
internal interface IPermissions
{
    /// <summary>Asks Windows, on another thread.</summary>
    Task<Permissions> LookAsync();
}
