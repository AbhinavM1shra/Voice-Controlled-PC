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

    /// <summary>The first in the list of cameras. It is saved as nothing.</summary>
    public const string FrontCamera = "The one in front";

    /// <summary>Why "Delete after" can't be changed while the list isn't kept.</summary>
    public const string OnlyWhenKept = "When the list is kept";

    public static readonly string[] Styles = ["Tidy", "Word for word"], Numbers = ["1,000,000", "10,00,000"], Positions = ["Top", "Bottom"];

    /// <summary>With pretend data: they change, and nothing happens.</summary>
    public ConnectedSettings(PretendApp app)
    {
        (Appearance, BarPosition) = (new Choice(Enum.GetNames<Appearance>()), app.BarPosition);
        Microphone = app.Microphone;
        TalkKey = new Choice(app.TalkKey);
        (Documents, Editors, LargeNumbers, LearnNames) = (app.Documents, app.Editors, app.LargeNumbers, app.LearnNames);
        (MarkUnsure, ShowPanel) = (app.MarkUnsure, app.ShowPanel);
        (KeepActivity, DeleteAfter) = (app.KeepActivity, app.DeleteAfter);
        (UpdateByItself, CheckForUpdates, EarlyVersions, AskBigDownloads) = (app.UpdateByItself, app.CheckForUpdates, app.EarlyVersions, app.AskBigDownloads);
        (Camera, CameraOffWhenAway, PointWithHead, FaceGestures, HandGestures) = (app.Camera, app.CameraOffWhenAway, app.PointWithHead, app.FaceGestures, app.HandGestures);
        (ClickByHolding, Steadiness, Gestures) = (app.ClickByHolding, app.Steadiness, app.Gestures);
        (Dictation, ListsByVoice, ClickThis) = (app.Dictation, app.ListsByVoice, app.ClickThis);
        (HandsFree, IgnoreOthers, Sounds, LongerRequests, FaceAndHands) = (app.HandsFree, app.IgnoreOthers, app.Sounds, app.LongerRequests, app.FaceAndHands);
    }

    /// <summary>As they were saved.</summary>
    public ConnectedSettings(AppSettings saved)
    {
        var voice = saved.Voice;
        Appearance = new Choice(Enum.GetNames<Appearance>(), saved.Appearance.ToString());
        BarPosition = new Choice(Positions, Positions[saved.BarAtBottom ? 1 : 0]);
        ShowBar = new Switch(voice.IsBarShown);
        Microphone = new Choice([("", DefaultMicrophone), .. voice.Microphone is { } m ? ((string, string)[])[(m.Id, m.Name)] : []], voice.Microphone?.Id ?? "");
        TalkKey = new Choice([.. TalkKeys.All.Select(k => (k, TalkKeys.NameOf(k)))], voice.TalkKey);
        Documents = new Choice(Styles, Styles[voice.TidyDocuments ? 0 : 1]);
        Editors = new Choice(Styles, Styles[voice.TidyEditors ? 0 : 1]);
        LargeNumbers = new Choice(Numbers, Numbers[voice.IndianNumbers ? 1 : 0]);
        LearnNames = new Switch(voice.LearnCorrections);
        (MarkUnsure, ShowPanel) = (new Switch(saved.MarksUnsure), new Switch(saved.ShowsWords));
        StartInTextBoxes = new Switch(voice.StartsInTextBoxes);
        KeepActivity = new Switch(saved.KeepsActivity);
        (UpdateByItself, EarlyVersions, UpdateChecks, AskBigDownloads) = (new Switch(saved.Updates.ByThemselves), new Switch(saved.Updates.Early), new Switch(saved.Updates.MayAsk), new Switch(saved.AsksBigDownloads));
        CheckForUpdates = new Choice([.. UpdateWishes.Choices.Zip(HowOften, (hours, words) => ($"{hours}", words))], $"{saved.Updates.EveryHours}");
        DeleteAfter = new Choice([.. AppSettings.ActivityChoices.Select(d => ($"{d}", $"{d} days"))], $"{saved.ActivityDays}") { CanChange = saved.KeepsActivity, Says = saved.KeepsActivity ? "" : OnlyWhenKept };
        Camera = new Choice([("", FrontCamera), .. voice.Camera.Length > 0 ? ((string, string)[])[(voice.Camera, voice.Camera)] : []], voice.Camera);
        (CameraOffWhenAway, PointWithHead, FaceGestures, HandGestures) = (new Switch(voice.CameraOffWhenAway), new Switch(voice.PointWithHead), new Switch(voice.FaceGestures), new Switch(voice.HandGestures));
        (ClickByHolding, Steadiness, Gestures) = (new Switch(voice.ClickByHolding), new Level(voice.Steadiness), new GestureSwitches(isReal: true) { On = voice.Gestures });
        (Dictation, ListsByVoice, ClickThis) = (new Switch(voice.Dictation), new Switch(voice.ListsByVoice), new Switch(voice.ClickThis));
        (HandsFree, IgnoreOthers, Sounds, LongerRequests, FaceAndHands) = (new Switch(voice.HandsFree), new Switch(voice.IgnoreOthers), new Switch(voice.Sounds), new Switch(voice.LongerRequests), new Switch(voice.FaceAndHands));
    }

    /// <summary>
    /// Where the user is when a setting changes, for the log: set-up says its page while it is open. A setting that nobody remembers changing can only be
    /// explained with this (27 Dec 2026: longer requests had been off for three days).
    /// </summary>
    public string ChangedAt { get; set; } = InSettings;

    public const string InSettings = "the settings";

    /// <summary>Windows, Light or Dark.</summary>
    public Choice Appearance { get; }

    /// <summary>The status bar is on the screen. Its ✕ and the icon's menu change it, too. The design doesn't have it, so it is only on the real page.</summary>
    public Switch ShowBar { get; } = new(true);

    /// <summary>Where the status bar is: Top or Bottom.</summary>
    public Choice BarPosition { get; }

    public bool IsBarAtBottom => BarPosition.Selected.Name == Positions[1];

    public Choice Microphone { get; }

    public Choice TalkKey { get; }

    public Switch HandsFree { get; }

    public Switch IgnoreOthers { get; }

    public Switch Sounds { get; }

    public Choice Documents { get; }

    public Choice Editors { get; }

    public Choice LargeNumbers { get; }

    public Switch LearnNames { get; }

    public Switch MarkUnsure { get; }

    public Switch ShowPanel { get; }

    /// <summary>What is said in a text box is typed, without "dictation mode". The design doesn't have it, so it is only on the real page.</summary>
    public Switch StartInTextBoxes { get; } = new(false);

    public Switch KeepActivity { get; }

    /// <summary>This and the next four are about new versions, of the app and of models.</summary>
    public Switch UpdateByItself { get; }

    public Choice CheckForUpdates { get; }

    public Switch EarlyVersions { get; }

    /// <summary>On the page Privacy. Off: nothing is ever asked.</summary>
    public Switch UpdateChecks { get; } = new(true);

    public Switch AskBigDownloads { get; }

    /// <summary>In the order of <see cref="UpdateWishes.Choices"/>.</summary>
    public static readonly string[] HowOften = ["Every 6 hours", "Once a day", "Once a week"];

    /// <summary>How long the list is kept: "30 days".</summary>
    public Choice DeleteAfter { get; }

    public Choice Camera { get; }

    public Switch CameraOffWhenAway { get; }

    public Switch PointWithHead { get; }

    public Switch FaceGestures { get; }

    public Switch HandGestures { get; }

    public GestureSwitches Gestures { get; }

    /// <summary>This and the next one are about the pointer that the head moves.</summary>
    public Switch ClickByHolding { get; }

    public Level Steadiness { get; }

    public Switch Dictation { get; }

    public Switch ListsByVoice { get; }

    public Switch ClickThis { get; }

    public Switch LongerRequests { get; }

    public Switch FaceAndHands { get; }
}
