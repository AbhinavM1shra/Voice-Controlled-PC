using Microsoft.Win32;

namespace Assistant.Voice;

/// <summary>Windows' list of programs that start when the user signs in. The tests have one of their own, so nothing is written on the PC.</summary>
public interface IStartList
{
    string? Get(string name);

    void Set(string name, string command);

    void Delete(string name);

    /// <summary>The user has turned it off in Windows Settings (Apps, Startup). Then it doesn't start, whatever is in the list.</summary>
    bool IsTurnedOffInWindows(string name);
}

/// <summary>Whether the app starts with Windows.</summary>
public enum StartState
{
    Off,
    On,

    /// <summary>It is in the list, and the user has turned it off in Windows Settings.</summary>
    TurnedOffInWindows,

    /// <summary>This copy is for development: its place can change, so it doesn't go into Windows' list.</summary>
    NotThisCopy,
}

/// <summary>Starts the app when the user signs in to Windows, near the clock and without a window. Only for an installed copy.</summary>
/// <param name="program">The app's own .exe file; null: this copy can't be started so.</param>
public sealed class StartWithWindows(IStartList list, string? program)
{
    /// <summary>The app's name in Windows' list. It stays the same when the app gets another name.</summary>
    public const string Name = "VoiceAccess";

    /// <summary>The option it starts with then.</summary>
    public const string Option = "--in-background";

    /// <summary>For this program: only an installed copy has a place that stays.</summary>
    public static StartWithWindows OfThisProgram() => new(new RegistryStartList(), AppFolders.IsInstalled ? Environment.ProcessPath : null);

    private string Command => $"\"{program}\" {Option}";

    public StartState Now => program is null ? StartState.NotThisCopy
        : list.Get(Name) is not { } command || !command.Equals(Command, StringComparison.OrdinalIgnoreCase) ? StartState.Off // or an older copy in another place
        : list.IsTurnedOffInWindows(Name) ? StartState.TurnedOffInWindows : StartState.On;

    /// <summary>Null: done; or why not, for the user.</summary>
    public string? Set(bool on)
    {
        if (program is null) return "Only an installed copy can start with Windows.";
        try
        {
            if (on) list.Set(Name, Command);
            else list.Delete(Name);
            return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return "Windows didn’t allow it.";
        }
    }
}

/// <summary>The list in the registry, for this user only.</summary>
internal sealed class RegistryStartList : IStartList
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public string? Get(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Run);
            return key?.GetValue(name) as string;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public void Set(string name, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Run);
        key.SetValue(name, command);
    }

    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Run, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    // Windows Settings writes 12 bytes there: the first one is even while it is on.
    public bool IsTurnedOffInWindows(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Approved);
            return key?.GetValue(name) is byte[] { Length: > 0 } state && state[0] % 2 == 1;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
