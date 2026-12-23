namespace Assistant.App.Engine;

/// <summary>Windows' own question for a PIN, face or fingerprint ("Windows Hello").</summary>
internal sealed class WindowsUser : IWindowsUser
{
    public Task<string?> ConfirmAsync(nint window, string why) => Assistant.Voice.WindowsUser.ConfirmAsync(window, why);
}
