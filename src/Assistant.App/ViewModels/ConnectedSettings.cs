using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>The settings that are connected, as the pages show them. In the real app <see cref="LiveSettings"/> does what they say.</summary>
internal sealed class ConnectedSettings
{
    /// <summary>With pretend data: they change, and nothing happens.</summary>
    public ConnectedSettings(PretendApp app) =>
        (Appearance, HandsFree, IgnoreOthers, LongerRequests, FaceAndHands) = (new Choice(Enum.GetNames<Appearance>()), app.HandsFree, app.IgnoreOthers, app.LongerRequests, app.FaceAndHands);

    /// <summary>As they were saved.</summary>
    public ConnectedSettings(AppSettings saved) =>
        (Appearance, HandsFree, IgnoreOthers, LongerRequests, FaceAndHands) = (new Choice(Enum.GetNames<Appearance>(), saved.Appearance.ToString()),
            new Switch(saved.Voice.HandsFree), new Switch(saved.Voice.IgnoreOthers), new Switch(saved.Voice.LongerRequests), new Switch(saved.Voice.FaceAndHands));

    /// <summary>Windows, Light or Dark.</summary>
    public Choice Appearance { get; }

    public Switch HandsFree { get; }

    public Switch IgnoreOthers { get; }

    public Switch LongerRequests { get; }

    public Switch FaceAndHands { get; }
}
