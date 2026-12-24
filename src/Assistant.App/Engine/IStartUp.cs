using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>Whether the app starts with Windows, for the pages.</summary>
internal interface IStartUp
{
    /// <summary>Only an installed copy can: one for development has no place that stays.</summary>
    bool CanChange { get; }

    bool IsOn { get; }

    /// <summary>The user has turned it off in Windows Settings, and has to turn it on there.</summary>
    bool IsTurnedOffInWindows { get; }

    /// <summary>Null: done; or why not, for the user.</summary>
    string? Set(bool on);
}

/// <summary>Windows' own list of programs.</summary>
internal sealed class RealStartUp(StartWithWindows? start = null) : IStartUp
{
    private readonly StartWithWindows _start = start ?? StartWithWindows.OfThisProgram(AppInfo.Id);

    public bool CanChange => _start.Now != StartState.NotThisCopy;

    public bool IsOn => _start.Now == StartState.On;

    public bool IsTurnedOffInWindows => _start.Now == StartState.TurnedOffInWindows;

    public string? Set(bool on) => _start.Set(on);
}
