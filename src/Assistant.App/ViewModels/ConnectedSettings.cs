using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>The settings that are connected, as the pages show them. In the real app <see cref="LiveSettings"/> does what they say.</summary>
internal sealed class ConnectedSettings
{
    /// <summary>The first in the list of microphones. It is saved as nothing.</summary>
    public const string DefaultMicrophone = "Windows’ default";

    /// <summary>With pretend data: they change, and nothing happens.</summary>
    public ConnectedSettings(PretendApp app)
    {
        Appearance = new Choice(Enum.GetNames<Appearance>());
        Microphone = app.Microphone;
        TalkKey = new Choice(app.TalkKey);
        (HandsFree, IgnoreOthers, Sounds, LongerRequests, FaceAndHands) = (app.HandsFree, app.IgnoreOthers, app.Sounds, app.LongerRequests, app.FaceAndHands);
    }

    /// <summary>As they were saved.</summary>
    public ConnectedSettings(AppSettings saved)
    {
        var voice = saved.Voice;
        Appearance = new Choice(Enum.GetNames<Appearance>(), saved.Appearance.ToString());
        Microphone = new Choice([("", DefaultMicrophone), .. voice.Microphone is { } m ? ((string, string)[])[(m.Id, m.Name)] : []], voice.Microphone?.Id ?? "");
        TalkKey = new Choice([.. TalkKeys.All.Select(k => (k, TalkKeys.NameOf(k)))], voice.TalkKey);
        (HandsFree, IgnoreOthers, Sounds, LongerRequests, FaceAndHands) = (new Switch(voice.HandsFree), new Switch(voice.IgnoreOthers), new Switch(voice.Sounds), new Switch(voice.LongerRequests), new Switch(voice.FaceAndHands));
    }

    /// <summary>Windows, Light or Dark.</summary>
    public Choice Appearance { get; }

    public Choice Microphone { get; }

    public Choice TalkKey { get; }

    public Switch HandsFree { get; }

    public Switch IgnoreOthers { get; }

    public Switch Sounds { get; }

    public Switch LongerRequests { get; }

    public Switch FaceAndHands { get; }
}
