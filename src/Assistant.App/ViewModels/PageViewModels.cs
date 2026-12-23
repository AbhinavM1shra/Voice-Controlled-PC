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
    /// <param name="open">Opens another page.</param>
    public HomeViewModel(PretendApp app, VoiceViewModel voice, LiveSettings? live, Action<string> open)
    {
        (_app, Voice, _live) = (app, voice, live);
        if (live is null) return;
        SetUpFace = new RelayCommand(() => open("settings/07-face-and-hands"));
        live.ProblemChanged += () => Changed("");
        // The window can stay open the whole day.
        new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Changed(nameof(Greeting)), Dispatcher.CurrentDispatcher).Start();
    }

    public VoiceViewModel Voice { get; }

    /// <summary>Null with pretend data.</summary>
    public ICommand? SetUpFace { get; }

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
internal sealed class FaceAndHandsViewModel : Observable
{
    private readonly ConnectedSettings _settings;
    private readonly VoiceViewModel? _voice;

    /// <param name="voice">The engine; null with pretend data.</param>
    /// <param name="live">The real settings; null with pretend data.</param>
    public FaceAndHandsViewModel(ConnectedSettings settings, VoiceViewModel? voice, LiveSettings? live)
    {
        (_settings, _voice) = (settings, live is null ? null : voice);
        if (live is null || voice is null) return;
        ShowOrHideCamera = new RelayCommand(() => live.ShowCamera(!voice.Now.IsCameraShown));
        SetUpAgain = new RelayCommand(live.SetUpFace);
        foreach (var each in (Setting[])[FaceAndHands, PointWithHead, FaceGestures, HandGestures]) each.PropertyChanged += (_, _) => Changed("");
        voice.PropertyChanged += (_, _) => Changed("");
    }

    private Switch FaceAndHands => _settings.FaceAndHands;

    /// <summary>At the top of the page, when nothing on it does anything now.</summary>
    public string Message => _voice is null ? "" : !FaceAndHands.IsOn ? "Face and hands is off. You can turn it on in Features."
        : !(PointWithHead.IsOn || FaceGestures.IsOn || HandGestures.IsOn) ? "Pointing, face gestures and hand gestures are all off, so the camera stays off." : "";

    /// <summary>The camera can be used now.</summary>
    public bool CanUseCamera => _voice is null || Message.Length == 0 && _voice.Now is { IsRunning: true, IsRestarting: false };

    /// <summary>There is a face to set up.</summary>
    public bool CanSetUp => _voice is null || CanUseCamera && (PointWithHead.IsOn || FaceGestures.IsOn);

    public Choice Camera => _settings.Camera;

    public Switch CameraOffWhenAway => _settings.CameraOffWhenAway;

    /// <summary>Null with pretend data.</summary>
    public ICommand? ShowOrHideCamera { get; }

    public string ShowName => _voice?.Now.IsCameraShown == true ? "Hide" : "Show";

    /// <summary>Null with pretend data.</summary>
    public ICommand? SetUpAgain { get; }

    public Switch PointWithHead => _settings.PointWithHead;

    public Switch FaceGestures => _settings.FaceGestures;

    public Switch HandGestures => _settings.HandGestures;

    public Switch ClickByHolding => _settings.ClickByHolding;

    public Level Steadiness => _settings.Steadiness;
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
/// <param name="permissions">What Windows says; null with pretend data, where everything is allowed.</param>
internal sealed class PermissionsViewModel(PretendApp app, IPermissions? permissions = null) : Observable
{
    private Permissions _now = permissions is null ? new(Permission.Allowed, Permission.Allowed) : new(Permission.Unknown, Permission.Unknown);

    /// <summary>Asks Windows again: the page is shown, or the user comes back to it from Windows Settings.</summary>
    public async Task LookAsync()
    {
        if (permissions is null) return;
        _now = await permissions.LookAsync();
        Changed("");
    }

    public PermissionState Microphone => new(_now.Microphone, "To hear you", "Turned off in Windows, so it can’t hear you");

    public PermissionState Camera => new(_now.Camera, "Only for face and hands", "Turned off in Windows, so it can’t see you");

    /// <summary>A program can't use the windows of one with more rights than it has: Windows doesn't let it.</summary>
    public string OtherApps => permissions is null || _now.IsAdministrator ? "So it can do what you say" : "Not in windows that run as administrator";

    /// <summary>The right page of Windows Settings; null with pretend data.</summary>
    public ICommand? ChangeMicrophone { get; } = permissions is null ? null : new RelayCommand(() => Windows.OpenSettings("privacy-microphone"));

    public ICommand? ChangeCamera { get; } = permissions is null ? null : new RelayCommand(() => Windows.OpenSettings("privacy-webcam"));

    public Switch AnswerWithoutMouse => app.AnswerWithoutMouse;

    public Choice HowToAllow => app.HowToAllow;

    public Choice OtherAppsAsk => app.OtherAppsAsk;
}

/// <summary>One line about what Windows allows.</summary>
/// <param name="help">The small text while it is allowed.</param>
/// <param name="off">The same when it is turned off.</param>
internal sealed class PermissionState(Permission now, string help, string off)
{
    public bool IsAllowed => now == Permission.Allowed;

    public bool IsNotAllowed => now is Permission.TurnedOff or Permission.BlockedByCompany;

    public string Words => now switch
    {
        Permission.Allowed => "Always allowed",
        Permission.TurnedOff => "Turned off",
        Permission.BlockedByCompany => "Blocked",
        _ => "",
    };

    public string Help => now switch
    {
        Permission.TurnedOff => off,
        Permission.BlockedByCompany => "Blocked by your company. Only they can allow it",
        _ => help,
    };
}

/// <summary>Privacy: what it keeps, and what leaves this PC.</summary>
internal sealed class PrivacyViewModel : Observable
{
    private readonly PretendApp _app;
    private readonly ConnectedSettings _settings;
    private readonly LiveSettings? _live;
    private string _copySays = "", _forgetSays = "";

    /// <param name="voice">What saves and forgets.</param>
    /// <param name="live">The real settings; null with pretend data.</param>
    public PrivacyViewModel(PretendApp app, ConnectedSettings settings, IVoice voice, LiveSettings? live)
    {
        (_app, _settings, _live) = (app, settings, live);
        if (live is null) return;
        SaveCopy = new RelayCommand(async () =>
        {
            if (Files.Save("Save a copy", $"{AppInfo.Name} copy.zip", "Zip file|*.zip") is not { } to) return;
            await live.Saved;
            CopySays = await voice.SaveCopyAsync(to) is { } why ? $"It could not be saved. {why}" : "Saved";
        });
        Forget = new RelayCommand<DependencyObject>(async from =>
        {
            if (!AskView.Ask(from, "Forget everything it learned?", "Your words, fixes, phrases, short names for apps, the list in Activity and the set-up of your head and face are deleted. Your settings stay. This can’t be undone.", "Forget")) return;
            ForgetSays = "Forgetting…";
            ForgetSays = await voice.ForgetEverythingAsync() ?? "All of it is gone";
        });
    }

    /// <summary>The same setting as on the page Activity.</summary>
    public Choice DeleteAfter => _settings.DeleteAfter;

    /// <summary>The same setting as "Learn names you correct" on the page Dictation.</summary>
    public Switch KeepCorrections => _live is null ? _app.KeepCorrections : _settings.LearnNames;

    public Switch KeepRecordings => _app.KeepRecordings;

    public Switch HelpTrain => _app.HelpTrain;

    /// <summary>This and the next one are null with pretend data.</summary>
    public ICommand? SaveCopy { get; }

    public ICommand? Forget { get; }

    /// <summary>How it went, in place of the row's small text.</summary>
    public string CopySays
    {
        get => _copySays;
        private set => Set(ref _copySays, value);
    }

    public string ForgetSays
    {
        get => _forgetSays;
        private set => Set(ref _forgetSays, value);
    }
}

/// <summary>Updates: new versions, and help.</summary>
internal sealed class UpdatesViewModel(PretendApp app, bool isReal = false)
{
    public string AboutHelp => isReal ? $"Version {AppInfo.Version}, languages and licences" : "Version, languages and licences";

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
internal sealed class GesturesViewModel(GestureSwitches gestures)
{
    public IReadOnlyList<Gesture> Face => gestures.Face;

    public IReadOnlyList<Gesture> Hands => gestures.Hands;

    public IReadOnlyList<Gesture> More => gestures.More;

    public ICommand PutBack { get; } = new RelayCommand(gestures.PutBack);
}

/// <summary>About.</summary>
internal sealed class AboutViewModel(PretendApp app, bool isReal = false)
{
    public string Version => $"Version {(isReal ? AppInfo.Version : app.Version)}. Works in {app.Language}. Speech and camera stay on this PC.";

    /// <summary>Null with pretend data.</summary>
    public ICommand? SeeLicences { get; } = !isReal ? null : new RelayCommand<DependencyObject>(from => DialogWindow.Show(from, "licences", new LicencesView(), LicencesView.Size));
}
