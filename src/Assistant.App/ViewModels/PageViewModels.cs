using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;

namespace Assistant.App.ViewModels;

/// <summary>Home: how it is going.</summary>
internal sealed class HomeViewModel : Observable
{
    private readonly PretendApp _app;
    private readonly LiveSettings? _live;

    /// <param name="live">The real settings; null with pretend data.</param>
    public HomeViewModel(PretendApp app, VoiceViewModel voice, LiveSettings? live)
    {
        (_app, Voice, _live) = (app, voice, live);
        if (live is null) return;
        live.ProblemChanged += () => Changed("");
        // The window can stay open the whole day.
        new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Changed(nameof(Greeting)), Dispatcher.CurrentDispatcher).Start();
    }

    public VoiceViewModel Voice { get; }

    /// <summary>What went wrong with the settings, if anything did.</summary>
    public string? Problem => _live?.Problem;

    public bool HasProblem => Problem is not null;

    /// <summary>With pretend data also the name of the pretend person.</summary>
    public string Greeting => _live is null ? $"{_app.Greeting}, {_app.UserName}" : GreetingAt(DateTime.Now);

    internal static string GreetingAt(DateTime time) => time.Hour switch
    {
        >= 4 and < 12 => "Good morning",
        >= 12 and < 17 => "Good afternoon",
        _ => "Good evening",
    };

    public string Download => string.Create(CultureInfo.InvariantCulture, $"Downloading, {_app.Download.Done:0.0} of {_app.Download.Total:0.0} GB");

    public double DownloadPercent => _app.Download.Done / _app.Download.Total * 100;
}

/// <summary>General: talking to it, and the app itself.</summary>
/// <param name="live">The real settings; null with pretend data.</param>
internal sealed class GeneralViewModel(PretendApp app, ConnectedSettings settings, LiveSettings? live)
{
    public Choice Microphone => settings.Microphone;

    /// <summary>Null with pretend data.</summary>
    public ICommand? TestMicrophone { get; } = live is null ? null : new RelayCommand(() => _ = live.TestMicrophoneAsync());

    public Choice TalkKey => settings.TalkKey;

    /// <summary>Chooses another one in a window of its own; null with pretend data.</summary>
    public ICommand? ChangeTalkKey { get; } = live is null ? null : new RelayCommand<DependencyObject>(from =>
        DialogWindow.Show(from, "talk-key", new TalkKeyView { DataContext = new TalkKeyViewModel(settings.TalkKey, TalkKeys.Offered()) }, TalkKeyView.Size));

    public Switch HandsFree => settings.HandsFree;

    public Switch IgnoreOthers => settings.IgnoreOthers;

    public Switch StartWithWindows => app.StartWithWindows;

    public Choice BarPosition => app.BarPosition;

    public Switch Sounds => settings.Sounds;

    /// <summary>Windows, Light or Dark. It changes the colours right away, also with pretend data.</summary>
    public Choice Appearance => settings.Appearance;

    public string Language => app.Language;
}

/// <summary>Dictation: how it types what is said.</summary>
internal sealed class DictationViewModel(PretendApp app, ConnectedSettings settings)
{
    public Choice Documents => settings.Documents;

    public Choice Editors => settings.Editors;

    public Choice LargeNumbers => settings.LargeNumbers;

    public Switch MarkUnsure => app.MarkUnsure;

    public Switch ShowPanel => app.ShowPanel;

    public Switch LearnNames => settings.LearnNames;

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

/// <summary>Features: how large each part is, and which are used.</summary>
/// <param name="isReal">Then a part that is not on this PC says so.</param>
internal sealed class FeaturesViewModel : Observable
{
    private readonly PretendApp _app;
    private readonly ConnectedSettings _settings;
    private readonly bool _isReal;
    private PartSizes? _sizes;

    public FeaturesViewModel(PretendApp app, ConnectedSettings settings, IParts parts, bool isReal)
    {
        (_app, _settings, _isReal) = (app, settings, isReal);
        _ = LookAsync(parts);
    }

    // The rows are there at once, and their sizes a moment later.
    private async Task LookAsync(IParts parts)
    {
        _sizes = await parts.SizesAsync();
        Changed("");
    }

    public string TalkingHelp => WithSize("Commands and dictation", _sizes?.Talking);

    public string LongerRequestsHelp => WithSize("“Tell Rahul I’m running late” in one go", _sizes?.LongerRequests);

    public string FaceAndHandsHelp => _isReal ? WithSize("Smile, point and swipe", _sizes?.FaceAndHands) : "Smile, point and swipe";

    public string Place => $"{_app.ModelsDrive}, {_app.ModelsUsed} used";

    public Switch LongerRequests => _settings.LongerRequests;

    public Switch FaceAndHands => _settings.FaceAndHands;

    public Choice Version => _app.LongerRequestsVersion;

    public Switch Dictation => _settings.Dictation;

    public Switch ClickThis => _settings.ClickThis;

    public Switch ListsByVoice => _settings.ListsByVoice;

    public Switch SmartSteps => _app.SmartSteps;

    private string WithSize(string words, long? bytes) => _sizes is null ? words : $"{words}. {(bytes is { } size ? Size(size) : "Not on this PC")}";

    /// <summary>As Windows shows it: "661 MB", "4.2 GB".</summary>
    internal static string Size(long bytes) => bytes < 1L << 30
        ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, bytes / (double)(1L << 20)):0} MB")
        : string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.0} GB");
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
