using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>"Start with Windows", on the page General and in set-up. Windows has the setting: it is asked each time the page is shown.</summary>
internal sealed class StartUpSwitch : Switch
{
    private readonly IStartUp _start;
    private bool _showing;

    public StartUpSwitch(IStartUp start) : base(start.IsOn)
    {
        _start = start;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsOn) || _showing) return;
            var why = start.Set(IsOn);
            Look();
            if (why is not null) Says = why;
        };
        Look();
    }

    /// <summary>Asks Windows again.</summary>
    public void Look()
    {
        _showing = true;
        IsOn = _start.IsOn;
        CanChange = _start.CanChange && !_start.IsTurnedOffInWindows;
        Says = !_start.CanChange ? "Only when it is installed" : _start.IsTurnedOffInWindows ? "Turned off in Windows Settings, under Startup apps" : "";
        _showing = false;
    }
}
