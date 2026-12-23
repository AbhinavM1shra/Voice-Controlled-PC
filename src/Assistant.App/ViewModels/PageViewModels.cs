using System.Globalization;
using Assistant.App.Pretend;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>Home: how it is going.</summary>
internal sealed class HomeViewModel(PretendApp app)
{
    public string Greeting => $"{app.Greeting}, {app.UserName}";

    public string Checked => $"Your microphone, camera and speech were checked when it started. Hold {app.TalkKey} and say what you need.";

    public string Download => string.Create(CultureInfo.InvariantCulture, $"Downloading, {app.Download.Done:0.0} of {app.Download.Total:0.0} GB");

    public double DownloadPercent => app.Download.Done / app.Download.Total * 100;
}

/// <summary>General: talking to it, and the app itself.</summary>
internal sealed class GeneralViewModel(PretendApp app, Action<Appearance> look)
{
    public Choice Microphone => app.Microphone;

    public string TalkKey => app.TalkKey;

    public Switch HandsFree => app.HandsFree;

    public Switch IgnoreOthers => app.IgnoreOthers;

    public Switch StartWithWindows => app.StartWithWindows;

    public Choice BarPosition => app.BarPosition;

    public Switch Sounds => app.Sounds;

    /// <summary>Windows, Light or Dark. This one is real: it changes the colours right away.</summary>
    public Choice Appearance { get; } = LookChoice(look);

    public string Language => app.Language;

    private static Choice LookChoice(Action<Appearance> look)
    {
        var choice = new Choice(Enum.GetNames<Appearance>());
        choice.PropertyChanged += (_, _) => look(Enum.Parse<Appearance>(choice.Selected.Name));
        return choice;
    }
}

/// <summary>Dictation: how it types what is said.</summary>
internal sealed class DictationViewModel(PretendApp app)
{
    public Choice Documents => app.Documents;

    public Choice Editors => app.Editors;

    public Choice LargeNumbers => app.LargeNumbers;

    public Switch MarkUnsure => app.MarkUnsure;

    public Switch ShowPanel => app.ShowPanel;

    public Switch LearnNames => app.LearnNames;

    public Switch FixRepeated => app.FixRepeated;
}

/// <summary>Face and hands: the camera, and what it follows.</summary>
internal sealed class FaceAndHandsViewModel(PretendApp app)
{
    public Choice Camera => app.Camera;

    public Switch CameraOffWhenAway => app.CameraOffWhenAway;

    public Switch PointWithHead => app.PointWithHead;

    public Switch FaceGestures => app.FaceGestures;

    public Switch HandGestures => app.HandGestures;

    public Switch ClickByHolding => app.ClickByHolding;

    public Level Steadiness => app.Steadiness;
}

/// <summary>Features: how large each part is and where it is kept.</summary>
internal sealed class FeaturesViewModel(PretendApp app)
{
    public string TalkingHelp => $"Commands and dictation. {app.TalkingSize}";

    public string LongerRequestsHelp => $"“Tell Rahul I’m running late” in one go. {app.LongerRequestsSize}";

    public string Place => $"{app.ModelsDrive}, {app.ModelsUsed} used";

    public Switch LongerRequests => app.LongerRequests;

    public Switch FaceAndHands => app.FaceAndHands;

    public Choice Version => app.LongerRequestsVersion;

    public Switch Dictation => app.Dictation;

    public Switch ClickThis => app.ClickThis;

    public Switch ListsByVoice => app.ListsByVoice;

    public Switch SmartSteps => app.SmartSteps;
}

/// <summary>Permissions: what it may do, and when it asks.</summary>
internal sealed class PermissionsViewModel(PretendApp app)
{
    public Switch AnswerWithoutMouse => app.AnswerWithoutMouse;

    public Choice HowToAllow => app.HowToAllow;

    public Choice OtherAppsAsk => app.OtherAppsAsk;
}

/// <summary>Privacy: what it keeps, and what leaves this PC.</summary>
internal sealed class PrivacyViewModel(PretendApp app)
{
    public Choice DeleteAfter => app.DeleteAfter;

    public Switch KeepCorrections => app.KeepCorrections;

    public Switch KeepRecordings => app.KeepRecordings;

    public Switch HelpTrain => app.HelpTrain;
}

/// <summary>Updates: new versions, and help.</summary>
internal sealed class UpdatesViewModel(PretendApp app)
{
    public string Version => $"Version {app.Version}. {app.LastCheck}";

    public Switch UpdateByItself => app.UpdateByItself;

    public Choice CheckForUpdates => app.CheckForUpdates;

    public Switch EarlyVersions => app.EarlyVersions;

    public string ModelsSize => app.ModelsUsed;

    public Switch AskBigDownloads => app.AskBigDownloads;
}

/// <summary>Your profile: who is signed in, and how.</summary>
internal sealed class ProfileViewModel(PretendApp app)
{
    public string Name => app.UserName;

    public string Letter => app.UserName[..1];

    public string Id => app.UserId;

    public Switch SignInWithWindows => app.SignInWithWindows;

    public Switch StaySignedIn => app.StaySignedIn;

    public Switch Sync => app.Sync;
}

/// <summary>Change gestures: which ones are on.</summary>
internal sealed class GesturesViewModel(PretendApp app)
{
    public IReadOnlyList<Gesture> Face => app.FaceSigns;

    public IReadOnlyList<Gesture> Hands => app.HandSigns;

    public IReadOnlyList<Gesture> More => app.MoreHandSigns;
}

/// <summary>About.</summary>
internal sealed class AboutViewModel(PretendApp app)
{
    public string Version => $"Version {app.Version}. Works in {app.Language}. Speech and camera stay on this PC.";
}
