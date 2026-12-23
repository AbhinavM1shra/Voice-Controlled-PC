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

    /// <summary>Why "Delete after" can't be changed while the list isn't kept.</summary>
    public const string OnlyWhenKept = "When the list is kept";

    public static readonly string[] Styles = ["Tidy", "Word for word"], Numbers = ["1,000,000", "10,00,000"];

    /// <summary>With pretend data: they change, and nothing happens.</summary>
    public ConnectedSettings(PretendApp app)
    {
        Appearance = new Choice(Enum.GetNames<Appearance>());
        Microphone = app.Microphone;
        TalkKey = new Choice(app.TalkKey);
        (Documents, Editors, LargeNumbers, LearnNames) = (app.Documents, app.Editors, app.LargeNumbers, app.LearnNames);
        (KeepActivity, DeleteAfter) = (app.KeepActivity, app.DeleteAfter);
        (Dictation, ListsByVoice, ClickThis) = (app.Dictation, app.ListsByVoice, app.ClickThis);
        (HandsFree, IgnoreOthers, Sounds, LongerRequests, FaceAndHands) = (app.HandsFree, app.IgnoreOthers, app.Sounds, app.LongerRequests, app.FaceAndHands);
    }

    /// <summary>As they were saved.</summary>
    public ConnectedSettings(AppSettings saved)
    {
        var voice = saved.Voice;
        Appearance = new Choice(Enum.GetNames<Appearance>(), saved.Appearance.ToString());
        Microphone = new Choice([("", DefaultMicrophone), .. voice.Microphone is { } m ? ((string, string)[])[(m.Id, m.Name)] : []], voice.Microphone?.Id ?? "");
        TalkKey = new Choice([.. TalkKeys.All.Select(k => (k, TalkKeys.NameOf(k)))], voice.TalkKey);
        Documents = new Choice(Styles, Styles[voice.TidyDocuments ? 0 : 1]);
        Editors = new Choice(Styles, Styles[voice.TidyEditors ? 0 : 1]);
        LargeNumbers = new Choice(Numbers, Numbers[voice.IndianNumbers ? 1 : 0]);
        LearnNames = new Switch(voice.LearnCorrections);
        KeepActivity = new Switch(saved.KeepsActivity);
        DeleteAfter = new Choice([.. AppSettings.ActivityChoices.Select(d => ($"{d}", $"{d} days"))], $"{saved.ActivityDays}") { CanChange = saved.KeepsActivity, Says = saved.KeepsActivity ? "" : OnlyWhenKept };
        (Dictation, ListsByVoice, ClickThis) = (new Switch(voice.Dictation), new Switch(voice.ListsByVoice), new Switch(voice.ClickThis));
        (HandsFree, IgnoreOthers, Sounds, LongerRequests, FaceAndHands) = (new Switch(voice.HandsFree), new Switch(voice.IgnoreOthers), new Switch(voice.Sounds), new Switch(voice.LongerRequests), new Switch(voice.FaceAndHands));
    }

    /// <summary>Windows, Light or Dark.</summary>
    public Choice Appearance { get; }

    public Choice Microphone { get; }

    public Choice TalkKey { get; }

    public Switch HandsFree { get; }

    public Switch IgnoreOthers { get; }

    public Switch Sounds { get; }

    public Choice Documents { get; }

    public Choice Editors { get; }

    public Choice LargeNumbers { get; }

    public Switch LearnNames { get; }

    public Switch KeepActivity { get; }

    /// <summary>How long the list is kept: "30 days".</summary>
    public Choice DeleteAfter { get; }

    public Switch Dictation { get; }

    public Switch ListsByVoice { get; }

    public Switch ClickThis { get; }

    public Switch LongerRequests { get; }

    public Switch FaceAndHands { get; }
}
