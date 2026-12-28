using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Cards;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.SetUp;

namespace Assistant.App.ViewModels;

/// <summary>Home: how it is going.</summary>
internal sealed class HomeViewModel : Observable
{
    private readonly PretendApp _app;
    private readonly LiveSettings? _live;
    private readonly SetUpParts? _setUp;

    /// <param name="live">The real settings; null with pretend data.</param>
    /// <param name="setUp">How far set-up is, and who the user is; null with pretend data.</param>
    /// <param name="setUpAt">Makes set-up at one page.</param>
    public HomeViewModel(PretendApp app, VoiceViewModel voice, LiveSettings? live, SetUpParts? setUp, Func<string, SetUpView> setUpAt, IModels? models = null)
    {
        (_app, Voice, _live, _setUp, _models) = (app, voice, live, setUp, models);
        if (live is null) return;
        if (models is not null)
        {
            var ours = Dispatcher.CurrentDispatcher;
            models.Changed += () => ours.BeginInvoke(() =>
            {
                foreach (var name in (string[])[nameof(HasDownload), nameof(DownloadTitle), nameof(Download), nameof(DownloadPercent), nameof(DownloadButton), nameof(CanSetUpFace), nameof(FaceWhyOff), nameof(NeedsFolder), nameof(CanTurnLongerOn), nameof(CanNotTurnLongerOn)]) Changed(name);
            });
            PauseOrGoOn = new RelayCommand(() =>
            {
                if (Now is not { } getting) return;
                if (getting.Now.State is GetState.Running or GetState.NoInternet) models.Pause(getting.Model);
                else models.Get(getting.Model, alsoMetered: getting.Now.State == GetState.Metered);
            });
        }
        GetFromFolder = new RelayCommand(() => _ = GetFromFolderAsync());
        SetUpFace = new RelayCommand<DependencyObject>(from => SetUpWindow.Show(from, setUpAt("face-and-hands/01-choose-what-to-use")));
        GoOn = new RelayCommand<DependencyObject>(from => SetUpWindow.Show(from, setUpAt("set-up/01-welcome")));
        if (setUp is not null)
        {
            var window = Dispatcher.CurrentDispatcher;
            setUp.Progress.Changed += () => Changed("");
            setUp.Profile.Changed += () => window.BeginInvoke(() => Changed(""));
        }
        live.ProblemChanged += () => Changed("");
        ShowBar = new RelayCommand(() => live.ShowBar(true));
        voice.PropertyChanged += (_, _) => BarChanged();
        live.Shown.ShowBar.PropertyChanged += (_, _) => BarChanged();
        TurnLongerOn = new RelayCommand(() =>
        {
            live.Shown.ChangedAt = "Home";
            live.Shown.LongerRequests.IsOn = true;
            live.Shown.ChangedAt = ConnectedSettings.InSettings;
        });
        foreach (var each in (Setting[])[live.Shown.Dictation, live.Shown.StartInTextBoxes, live.Shown.LongerRequests]) each.PropertyChanged += (_, _) => Changed("");
        // The window can stay open the whole day.
        new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Changed(nameof(Greeting)), Dispatcher.CurrentDispatcher).Start();
    }

    public VoiceViewModel Voice { get; }

    /// <summary>Null with pretend data.</summary>
    public ICommand? SetUpFace { get; }

    /// <summary>The models for face and hands are here, or can be got.</summary>
    public bool CanSetUpFace => _live is null || _models is null || _models.Of(ModelOf.FaceAndHands).IsHere || _models.CanDownload;

    public string? FaceWhyOff => CanSetUpFace ? null : Later.Words;

    /// <summary>Opens set-up where it was left.</summary>
    public ICommand? GoOn { get; }

    /// <summary>Set-up was closed before its end.</summary>
    public bool NeedsSetUp => _setUp is { Progress.IsFinished: false };

    /// <summary>Only short commands are understood, because the user, or set-up, has turned the rest off (27 Dec 2026).</summary>
    public bool IsLongerOff => _live?.Shown.LongerRequests.IsOn == false;

    /// <summary>Their model is on this PC. Otherwise the page Features says how to get it, or why this PC can't have it.</summary>
    public bool CanTurnLongerOn => _models?.Of(ModelOf.LongerRequests).IsHere == true || _models?.Of(ModelOf.LongerRequestsSmaller).IsHere == true;

    public bool CanNotTurnLongerOn => !CanTurnLongerOn;

    /// <summary>Null with pretend data.</summary>
    public ICommand? TurnLongerOn { get; }

    /// <summary>
    /// Nobody sees the status bar: it is hidden, or it has failed. Only the icon's menu could show it again (28 Dec 2026). While voice control starts it is
    /// not known yet whether the bar is there, so then it counts what was chosen.
    /// </summary>
    public bool IsBarAway => _live is not null && (HasBarFailed || (Voice.Now.State == VoiceState.Starting ? !_live.Shown.ShowBar.IsOn : !Voice.Now.IsBarShown));

    private bool HasBarFailed => Voice.Now.HasBarFailed;

    public string BarTitle => HasBarFailed ? "The bar has stopped working" : "The bar is hidden";

    // True whatever else is going on: the microphone can be gone at the same time.
    public string BarHelp => HasBarFailed ? "Without it you can’t see what was heard" : "It shows what it heard and what it does";

    /// <summary>Null with pretend data.</summary>
    public ICommand? ShowBar { get; }

    private void BarChanged()
    {
        foreach (var name in (string[])[nameof(IsBarAway), nameof(BarTitle), nameof(BarHelp)]) Changed(name);
    }

    /// <summary>What went wrong with the settings or with the folder that was picked, if anything did.</summary>
    public string? Problem => _live?.Problem ?? (_folderSays.Length > 0 ? _folderSays : null);

    /// <summary>It can't hear without its speech model, and only a folder can have that now.</summary>
    public bool NeedsFolder => _live is not null && _models is not null && ModelWords.NeedsFolder(_models, ModelOf.Talking);

    /// <summary>Null with pretend data.</summary>
    public ICommand? GetFromFolder { get; }

    private string _folderSays = "";

    private async Task GetFromFolderAsync()
    {
        _folderSays = await ModelWords.GetFromFolderAsync(_models!, [ModelOf.Talking]);
        Changed("");
    }

    public bool HasProblem => Problem is not null;

    /// <summary>With pretend data also the name of the pretend person.</summary>
    public string Greeting => _live is null ? $"{_app.Greeting}, {_app.UserName}"
        : _setUp?.Profile is { IsSignedIn: true, Name: var name } ? $"{GreetingAt(DateTime.Now)}, {name}" : GreetingAt(DateTime.Now);

    internal static string GreetingAt(DateTime time) => time.Hour switch
    {
        >= 4 and < 12 => "Good morning",
        >= 12 and < 17 => "Good afternoon",
        _ => "Good evening",
    };

    // ---- How to dictate, among what to try saying --------------------------------------------------------

    /// <summary>False with pretend data: the design doesn't say it.</summary>
    public bool CanDictate => _live?.Shown.Dictation.IsOn == true;

    private bool StartsItself => _live?.Shown.StartInTextBoxes.IsOn == true;

    public string DictateSay => StartsItself ? "“See you at 5”" : "“Dictation mode”";

    public string DictateDoes => StartsItself ? "In a text box, it types what you say" : "Types what you say, until you say “command mode”";

    // ---- The card about a download: only there while there is one -----------------------------------------

    private static readonly ModelOf[] Models = [ModelOf.Talking, ModelOf.LongerRequests, ModelOf.LongerRequestsSmaller, ModelOf.FaceAndHands];

    private (ModelOf Model, Getting Now)? Now => _models is null ? null : Models.Select(m => (Model: m, Now: _models.Of(m).Getting)).Where(g => g.Now is not null).Select(g => ((ModelOf, Getting)?)(g.Model, g.Now!)).FirstOrDefault();

    public bool HasDownload => _live is null || Now is not null;

    public string DownloadTitle => Now is { Model: var model } ? ModelWords.Name(model) : "Longer requests";

    public string Download => _live is null ? string.Create(CultureInfo.InvariantCulture, $"Downloading, {_app.Download.Done:0.0} of {_app.Download.Total:0.0} GB") : Now is { Now: var now } ? ModelWords.Says(now) : "";

    public double DownloadPercent => _live is null ? _app.Download.Done / _app.Download.Total * 100 : Now?.Now.Percent ?? 0;

    public string DownloadButton => Now switch { null or { Now.State: GetState.Running or GetState.NoInternet } => "Pause", { Now.State: GetState.Paused } => "Go on", { Now.State: GetState.Metered } => "Get it anyway", _ => "Try again" };

    /// <summary>Null with pretend data.</summary>
    public ICommand? PauseOrGoOn { get; }

    private readonly IModels? _models;
}

/// <summary>General: talking to it, and the app itself.</summary>
/// <param name="live">The real settings; null with pretend data.</param>
/// <param name="startUp">Starting with Windows; null with pretend data.</param>
internal sealed class GeneralViewModel(PretendApp app, ConnectedSettings settings, LiveSettings? live, IStartUp? startUp = null)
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

    public Switch StartWithWindows { get; } = startUp is null ? app.StartWithWindows : new StartUpSwitch(startUp);

    /// <summary>False with pretend data.</summary>
    public bool IsReal { get; } = live is not null;

    public Switch ShowBar => settings.ShowBar;

    public Choice BarPosition => settings.BarPosition;

    public Switch Sounds => settings.Sounds;

    /// <summary>Windows, Light or Dark. It changes the colours right away, also with pretend data.</summary>
    public Choice Appearance => settings.Appearance;

    public string Language => app.Language;
}

/// <summary>Dictation: how it types what is said.</summary>
internal sealed class DictationViewModel(PretendApp app, ConnectedSettings settings, bool isReal)
{
    /// <summary>False with pretend data.</summary>
    public bool IsReal => isReal;

    public Switch StartInTextBoxes => settings.StartInTextBoxes;

    public Choice Documents => settings.Documents;

    public Choice Editors => settings.Editors;

    public Choice LargeNumbers => settings.LargeNumbers;

    public Switch MarkUnsure => settings.MarkUnsure;

    public Switch ShowPanel => settings.ShowPanel;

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
    /// <param name="models">Whether its models are here.</param>
    public FaceAndHandsViewModel(ConnectedSettings settings, VoiceViewModel? voice, LiveSettings? live, IModels? models = null)
    {
        (_settings, _voice, _models) = (settings, live is null ? null : voice, models);
        if (live is null || voice is null) return;
        var ours = Dispatcher.CurrentDispatcher;
        if (models is not null) models.Changed += () => ours.BeginInvoke(() => Changed(""));
        ShowOrHideCamera = new RelayCommand(() => live.ShowCamera(!voice.Now.IsCameraShown));
        foreach (var each in (Setting[])[FaceAndHands, PointWithHead, FaceGestures, HandGestures]) each.PropertyChanged += (_, _) => Changed("");
        voice.PropertyChanged += (_, _) => Changed("");
    }

    private Switch FaceAndHands => _settings.FaceAndHands;

    /// <summary>At the top of the page, when nothing on it does anything now.</summary>
    public string Message => _voice is null ? "" : !FaceAndHands.IsOn ? "Face and hands is off. You can turn it on in Features."
        : !(PointWithHead.IsOn || FaceGestures.IsOn || HandGestures.IsOn) ? "Pointing, face gestures and hand gestures are all off, so the camera stays off."
        : _models is { } models && !models.Of(ModelOf.FaceAndHands).IsHere ? "What it needs for this is not on this PC yet. See Features." : "";

    private readonly IModels? _models;

    /// <summary>The camera can be used now.</summary>
    public bool CanUseCamera => _voice is null || Message.Length == 0 && _voice.Now is { IsRunning: true, IsRestarting: false };

    /// <summary>Its models are here, and voice control runs. What is off is turned on by it.</summary>
    public bool CanSetUp => _voice is null || _voice.Now is { IsRunning: true, IsRestarting: false } && _models?.Of(ModelOf.FaceAndHands).IsHere != false;

    public Choice Camera => _settings.Camera;

    public Switch CameraOffWhenAway => _settings.CameraOffWhenAway;

    /// <summary>Null with pretend data.</summary>
    public ICommand? ShowOrHideCamera { get; }

    public string ShowName => _voice?.Now.IsCameraShown == true ? "Hide" : "Show";

    /// <summary>The head moves the pointer, so the words that put it back in the middle help. The design doesn't have that row.</summary>
    public bool CanRecenter => _voice is not null && FaceAndHands.IsOn && PointWithHead.IsOn;

    /// <summary>The design has two buttons here. The gesture guide needs a way in, too.</summary>
    public bool IsReal => _voice is not null;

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
    private readonly IParts _parts;
    private readonly IModels _models;
    private readonly Choice _version;
    private PartSizes? _sizes;
    private string _placeSays = "";
    private bool _busy, _showing;

    public FeaturesViewModel(PretendApp app, ConnectedSettings settings, IParts parts, bool isReal, IModels? models = null)
    {
        (_app, _settings, _isReal, _parts, _models) = (app, settings, isReal, parts, models ?? new PretendModels());
        _version = app.LongerRequestsVersion;
        _ = LookAsync();
        if (!isReal) return;
        _version = new Choice([Smaller, Full], Full);
        Do = new RelayCommand<Button>(button => _ = DoAsync(button, (ModelOf)button.Tag));
        Move = new RelayCommand<DependencyObject>(from => _ = MoveAsync(from));
        FreeUp = new RelayCommand(() => ShowFreeUp());
        _version.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Choice.Selected) && !_showing) SwitchVersion();
        };
        ShowVersion();
        settings.FaceAndHands.PropertyChanged += (_, _) => Changed(nameof(FaceAndHandsSays));
        var window = Dispatcher.CurrentDispatcher;
        _models.Changed += () => window.BeginInvoke(() =>
        {
            ShowVersion();
            Changed("");
            // Something was got or removed: then its size is another one.
            if (!All.Any(m => _models.Of(m).Getting is { State: GetState.Running })) _ = LookAsync();
        });
    }

    // The rows are there at once, and their sizes a moment later.
    private async Task LookAsync()
    {
        var sizes = await _parts.SizesAsync();
        if (sizes == _sizes) return;
        _sizes = sizes;
        Changed("");
    }

    public string TalkingHelp => Help("Commands and dictation", _sizes?.Talking, ModelOf.Talking);

    public string LongerRequestsHelp => Help("“Tell Rahul I’m running late” in one go", _sizes?.LongerRequests, Longer);

    public string FaceAndHandsHelp => _isReal ? Help("Smile, point and swipe", _sizes?.FaceAndHands, ModelOf.FaceAndHands) : "Smile, point and swipe";

    // The one that is here, or on its way; else the best.
    private ModelOf Longer => _models.Of(ModelOf.LongerRequestsSmaller) is { IsHere: true } or { Getting: not null } && _models.Of(ModelOf.LongerRequests) is { IsHere: false, Getting: null } ? ModelOf.LongerRequestsSmaller : ModelOf.LongerRequests;

    // ---- Getting and removing. In the real app the button is called what it does now. ----------------------

    /// <summary>Null with pretend data, as the others.</summary>
    public ICommand? Do { get; }

    public string LongerRequestsButton => NameOf(Longer);

    public string FaceAndHandsButton => NameOf(ModelOf.FaceAndHands);

    public string TalkingButton => NameOf(ModelOf.Talking);

    public ModelOf TalkingModel => ModelOf.Talking;

    /// <summary>Nothing works without it, so it can't be removed; but it can be missing.</summary>
    public bool NeedsTalking => _isReal && !_models.Of(ModelOf.Talking).IsHere;

    public ModelOf LongerRequestsModel => Longer;

    public ModelOf FaceAndHandsModel => ModelOf.FaceAndHands;

    public bool CanDoLongerRequests => CanDo(Longer);

    public bool CanDoFaceAndHands => CanDo(ModelOf.FaceAndHands);

    /// <summary>Why the button is off, for its tip and for screen readers.</summary>
    public string? LongerRequestsWhyOff => WhyOff(Longer);

    public string? FaceAndHandsWhyOff => WhyOff(ModelOf.FaceAndHands);

    private string NameOf(ModelOf model) => !_isReal || _models.Of(model) is { IsHere: true, Getting: null } ? "Remove"
        : ModelWords.NeedsFolder(_models, model) ? ModelWords.FromFolder
        : _models.Of(model).Getting switch
        {
            { State: GetState.Running or GetState.NoInternet } => "Pause",
            { State: GetState.Metered } => "Get it anyway",
            { State: GetState.Paused } => "Go on",
            not null => "Try again",
            _ => "Get it",
        };

    private bool CanDo(ModelOf model) => !_isReal || !_busy && WhyOff(model) is null;

    private string? WhyOff(ModelOf model) => !_isReal || _models.Of(model) is not { } now || now is { IsHere: true, IsOurs: true } || now.Getting is not null ? null
        : now.IsPartOfApp ? "Comes with the app" : now.IsHere ? AddedByHand : null;

    private const string AddedByHand = "Added by hand";

    private async Task DoAsync(DependencyObject from, ModelOf model)
    {
        var now = _models.Of(model);
        _says.Clear();
        if (now is { IsHere: true, Getting: null })
        {
            if (!AskView.Ask(from, $"Remove {ModelWords.Name(model).ToLowerInvariant()}?", $"This frees {Size(now.Bytes)}. {ModelWords.ComesBack(_models)}", "Remove")) return;
            await BusyAsync(async () => _says[model] = await _models.RemoveAsync(model) ?? "");
            return;
        }
        if (ModelWords.NeedsFolder(_models, model))
        {
            _says[model] = await ModelWords.GetFromFolderAsync(_models, [model]);
            Changed("");
            return;
        }
        switch (now.Getting?.State)
        {
            case GetState.Running or GetState.NoInternet:
                _models.Pause(model);
                break;
            case GetState.Metered:
                _models.Get(model, alsoMetered: true);
                break;
            default:
                if (now.Getting is not null) _models.Get(model, alsoMetered: !_settings.AskBigDownloads.IsOn);
                else if (ModelWords.MayGet(from, _models, ModelWords.Missing(now), _settings.AskBigDownloads) is { } metered) _models.Get(model, metered);
                break;
        }
    }

    // Why something was not removed, until the next button.
    private readonly Dictionary<ModelOf, string> _says = [];

    public string TalkingSays => _says.GetValueOrDefault(ModelOf.Talking) ?? "";

    public string LongerRequestsSays => _says.GetValueOrDefault(Longer) ?? "";

    public string FaceAndHandsSays => _says.GetValueOrDefault(ModelOf.FaceAndHands) is { Length: > 0 } why ? why : FaceAndHands.Says;

    private async Task BusyAsync(Func<Task> work)
    {
        _busy = true;
        Changed("");
        try
        {
            await work();
        }
        finally
        {
            _busy = false;
            await LookAsync();
            Changed("");
        }
    }

    // ---- Size and place ------------------------------------------------------------------------------------

    private string Smaller => Size(_models.Of(ModelOf.LongerRequestsSmaller).Bytes);

    private string Full => $"Full, {Size(_models.Of(ModelOf.LongerRequests).Bytes)}";

    public Choice Version => _version;

    public string VersionHelp => !_isReal ? "Smaller is faster" : VersionWhyOff ?? "Smaller is faster, and a little less accurate";

    public bool CanChooseVersion => VersionWhyOff is null && !_busy;

    private string? VersionWhyOff => !_isReal ? null : _models.Of(Longer) is { IsHere: true, IsOurs: false } ? AddedByHand : _models.CanDownload ? null : Later.Words;

    private void ShowVersion()
    {
        _showing = true;
        _version.Select(_version.Options[Longer == ModelOf.LongerRequestsSmaller ? 0 : 1].Name);
        _showing = false;
    }

    /// <summary>The other version: it is got, and then takes the place of the one there is. Before that nothing changes.</summary>
    private void SwitchVersion()
    {
        var to = _version.Selected == _version.Options[0] ? ModelOf.LongerRequestsSmaller : ModelOf.LongerRequests;
        ShowVersion();
        if (to == Longer || Inside() is not { } from || ModelWords.MayGet(from, _models, ModelWords.Missing(_models.Of(to)), _settings.AskBigDownloads) is not { } metered) return;
        _models.SwitchTo(to, metered);
    }

    /// <summary>Something on the page, for the question before a download.</summary>
    public Func<DependencyObject?> Inside { get; set; } = () => null;

    public string Place => !_isReal ? $"{_app.ModelsDrive}, {_app.ModelsUsed} used"
        : _placeSays.Length > 0 ? _placeSays
        : OurBytes > 0 ? $"{Drive}, {Size(OurBytes)} used" : _models.CanDownload ? Drive : All.Any(m => _models.Of(m).IsHere) ? AddedByHand : Later.Words;

    private string Drive => System.IO.Path.GetPathRoot(_models.Folder) is { Length: >= 2 } root && root[1] == ':' ? $"{root[..2]} drive" : _models.Folder;

    private static readonly ModelOf[] All = [ModelOf.Talking, ModelOf.LongerRequests, ModelOf.LongerRequestsSmaller, ModelOf.FaceAndHands];

    private long OurBytes => All.Select(_models.Of).Where(m => m.IsOurs).Sum(m => m.Bytes);

    public ICommand? Move { get; }

    public ICommand? FreeUp { get; }

    public bool CanMove => !_isReal || !_busy && (OurBytes > 0 || _models.CanDownload);

    public bool CanFreeUp => !_isReal || !_busy;

    /// <summary>Opens the card "Free up space".</summary>
    public Action ShowFreeUp { get; set; } = () => { };

    private async Task MoveAsync(DependencyObject from)
    {
        if (Files.Folder("Where to keep the models") is not { } to) return;
        await BusyAsync(async () =>
        {
            PlaceSays("Moving…");
            PlaceSays(await _models.MoveAsync(to) ?? "");
        });
    }

    private void PlaceSays(string words)
    {
        _placeSays = words;
        Changed(nameof(Place));
    }

    public Switch LongerRequests => _settings.LongerRequests;

    public Switch FaceAndHands => _settings.FaceAndHands;

    public Switch Dictation => _settings.Dictation;

    public Switch ClickThis => _settings.ClickThis;

    public Switch ListsByVoice => _settings.ListsByVoice;

    public Switch SmartSteps => _app.SmartSteps;

    private string Help(string words, long? bytes, ModelOf model) => _isReal && _models.Of(model).Getting is { } getting ? ModelWords.Says(getting)
        : _sizes is null ? words : $"{words}. {(bytes is { } size ? Size(size) : _models.CanDownload ? "Not on this PC" : $"Not on this PC. {ModelWords.DownloadsLater}")}";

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
        // As long as there is nothing to ask, the switch would promise something.
        UpdateChecks = live is not null && !voice.Updates.CanUpdate ? new Switch(false) { CanChange = false, Says = Later.Words } : settings.UpdateChecks;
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

    /// <summary>Off: nothing is ever asked about new versions.</summary>
    public Switch UpdateChecks { get; }

    /// <summary>In the design there is a button that opens the page Updates.</summary>
    public bool IsPretend => _live is null;

    public bool IsReal => !IsPretend;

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
internal sealed class UpdatesViewModel : Observable
{
    private readonly PretendApp app;
    private readonly bool isReal;
    private string _reportSays = "";

    /// <param name="voice">The real engine; null with pretend data.</param>
    /// <param name="settings">The real settings, with that engine.</param>
    public UpdatesViewModel(PretendApp app, IVoice? voice = null, ConnectedSettings? settings = null)
    {
        (this.app, isReal) = (app, voice is not null);
        if (voice is null) return;
        (_updates, _models, _settings) = (voice.Updates, voice.Models, settings);
        Connect(voice, settings!);
        SaveReport = new RelayCommand(async () =>
        {
            if (Files.Save("Save a report", $"{AppInfo.Name} report {DateTime.Now:yyyy-MM-dd}", "Zip file|*.zip") is not { } to) return;
            ReportSays = "Looking at this PC…";
            ReportSays = await voice.SaveReportAsync(to) is { } why ? $"It could not be saved. {why}" : "Saved. Look into it before you give it to anybody";
        });
    }

    /// <summary>Null with pretend data.</summary>
    public ICommand? SaveReport { get; }

    public string ReportButton => isReal ? "Save" : "Send a report";

    public string ReportHelp => isReal ? "Saves a report you can look into. No spoken words, no names" : "You see everything before it’s sent";

    /// <summary>How the last one went, in place of the row's small text.</summary>
    public string ReportSays
    {
        get => _reportSays;
        private set => Set(ref _reportSays, value);
    }

    public string AboutHelp => isReal ? $"Version {AppInfo.Version}, languages and licences" : "Version, languages and licences";

    // ---- New versions of the app --------------------------------------------------------------------------

    private readonly IUpdates? _updates;
    private readonly ConnectedSettings? _settings;

    /// <summary>There is a place where new versions come from. Not yet (24 Dec 2026): then the rows say "Coming later".</summary>
    public bool CanUpdate => !isReal || _updates!.CanUpdate;

    private UpdateNow Now => _updates?.Now ?? new UpdateNow(UpdateState.UpToDate);

    private bool IsOff => _settings is { UpdateChecks.IsOn: false };

    /// <summary>The picture is a tick. False: the arrow of an update.</summary>
    public bool IsUpToDate => Now.State is UpdateState.UpToDate or UpdateState.Unknown && !IsOff;

    public bool IsNotUpToDate => !IsUpToDate;

    public string UpdateTitle => !isReal ? "You’re up to date" : UpdateWords.Title(Now, IsOff);

    /// <summary>The version, and when it was looked the last time; or what there is to say about the new one.</summary>
    public string Version => !isReal ? $"Version {app.Version}. {app.LastCheck}" : UpdateWords.Help(Now, IsOff, _settings!.UpdateByItself.IsOn, DateTimeOffset.Now);

    public string UpdateButton => UpdateWords.Button(Now);

    public bool CanPressUpdate => !IsOff && Now.State is not (UpdateState.Looking or UpdateState.Getting);

    /// <summary>Null with pretend data.</summary>
    public ICommand? DoUpdate { get; private set; }

    public Switch UpdateByItself => isReal && !CanUpdate ? LaterSwitch : _settings?.UpdateByItself ?? app.UpdateByItself;

    public Choice CheckForUpdates => isReal && !CanUpdate ? LaterChoice : _settings?.CheckForUpdates ?? app.CheckForUpdates;

    public Switch EarlyVersions => isReal && !CanUpdate ? LaterSwitch : _settings?.EarlyVersions ?? app.EarlyVersions;

    /// <summary>It counts for models, too.</summary>
    public Switch AskBigDownloads => isReal && !CanUpdate && _models?.CanDownload != true ? LaterSwitch : _settings?.AskBigDownloads ?? app.AskBigDownloads;

    // What is not connected must not look as if it was on.
    private static Switch LaterSwitch { get; } = new(false) { CanChange = false, Says = Later.Words };

    private static Choice LaterChoice { get; } = new(ConnectedSettings.HowOften) { CanChange = false, Says = Later.Words };

    // ---- The words that the design has on the status bar, with their buttons ---------------------------------

    public bool HasMessage => _updates?.Message is not null;

    public string MessageTitle => _updates?.Message?.Title ?? "";

    public string MessageText => _updates?.Message?.Text ?? "";

    public ICommand? ReadMessage { get; private set; }

    /// <summary>Face and hands is on, and its models are not on this PC.</summary>
    public bool NeedsFace => _settings is { FaceAndHands.IsOn: true } && _models?.Of(ModelOf.FaceAndHands).IsHere == false;

    public string ModelsSize => app.ModelsUsed;

    private readonly IModels? _models;

    // ---- Free up space, and remove --------------------------------------------------------------------------

    /// <summary>The design has the card, and no row that opens it.</summary>
    public bool IsReal => isReal;

    public ICommand? FreeUp { get; private set; }

    public ICommand? Remove { get; private set; }

    public bool CanRemove => !isReal || _removal!.CanRemove;

    public string? RemoveWhyOff => CanRemove ? null : "Only when it is installed";

    private IRemoval? _removal;

    /// <summary>Something on the page, for a card that opens over it.</summary>
    public Action<CardViewModel> ShowCard { get; set; } = card => Windows.Show(new CardWindow(card, wasAsked: true));

    private void Connect(IVoice voice, ConnectedSettings settings)
    {
        ShowCard = card => Windows.Show(new CardWindow(card, wasAsked: true, settings.IsBarAtBottom));
        DoUpdate = new RelayCommand(() => _ = PressedAsync());
        ReadMessage = new RelayCommand(voice.Updates.ReadMessage);
        _removal = voice.Removal;
        FreeUp = new RelayCommand(() => ShowCard(new FreeUpCard(voice.Models, voice.Activity)));
        Remove = new RelayCommand(() => ShowCard(UpdateCards.Remove(_removal.Ask)));
        var window = Dispatcher.CurrentDispatcher;
        voice.Updates.Changed += () => window.BeginInvoke(() => Changed(""));
        voice.Models.Changed += () => window.BeginInvoke(() => Changed(""));
        foreach (var setting in (Setting[])[settings.UpdateChecks, settings.UpdateByItself, settings.FaceAndHands]) setting.PropertyChanged += (_, _) => Changed("");
    }

    private async Task PressedAsync()
    {
        switch (Now.State)
        {
            case UpdateState.Ready:
                _updates!.AskRestart();
                break;
            case UpdateState.There:
                await _updates!.GetAsync();
                break;
            default:
                await _updates!.CheckAsync();
                break;
        }
        if (Now.State == UpdateState.NoAnswer) ShowCard(UpdateCards.NoAnswer(() => _ = PressedAsync()));
    }
}

/// <summary>What the page Updates and the status bar say about a new version. The same words everywhere.</summary>
internal static class UpdateWords
{
    public static string Title(UpdateNow now, bool isOff) => now.State switch
    {
        UpdateState.Ready => $"Version {now.Version} is ready",
        _ when isOff => "Update checks are off",
        UpdateState.Looking => "Looking for a new version…",
        UpdateState.There => $"Version {now.Version} is there",
        UpdateState.Getting => $"Getting version {now.Version}",
        UpdateState.NoAnswer => "Couldn’t check for updates",
        UpdateState.Unknown => $"Version {AppInfo.Version}",
        _ => "You’re up to date",
    };

    public static string Help(UpdateNow now, bool isOff, bool byThemselves, DateTimeOffset at) => now.State switch
    {
        UpdateState.Ready => byThemselves ? Ready : "It installs when you restart it here",
        _ when isOff => "You can turn them on in Privacy",
        UpdateState.Getting => $"{now.Percent}% done. You can go on using it",
        UpdateState.There => $"You have version {AppInfo.Version}",
        UpdateState.NoAnswer => $"Version {AppInfo.Version} still works, and it’ll try again by itself",
        UpdateState.Unknown => "It has not looked for a new one yet",
        UpdateState.Looking => $"You have version {AppInfo.Version}",
        _ => $"Version {AppInfo.Version}. {Looked(now.Looked, at)}",
    };

    /// <summary>Screen 01 of the design.</summary>
    public const string Ready = "It installs next time you start";

    public static string Button(UpdateNow now) => now.State switch
    {
        UpdateState.Ready => "Restart now",
        UpdateState.There => "Get it",
        UpdateState.NoAnswer => "Try again",
        _ => "Check now",
    };

    /// <summary>"Checked today at 11:40 am"</summary>
    internal static string Looked(DateTimeOffset? looked, DateTimeOffset at)
    {
        if (looked is not { } then) return "Not checked yet";
        then = then.ToOffset(at.Offset);
        var time = then.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();
        return then.Date == at.Date ? $"Checked today at {time}" : then.Date == at.Date.AddDays(-1) ? $"Checked yesterday at {time}" : string.Create(CultureInfo.InvariantCulture, $"Checked on {then:d MMMM}");
    }
}

/// <summary>Your profile: who is signed in, and how.</summary>
internal class ProfileViewModel(PretendApp app) : Observable
{
    public virtual bool IsReal => false;

    public virtual string Name => app.UserName;

    public string Letter => Name[..1].ToUpperInvariant();

    public virtual string Id => app.UserId;

    public Switch SignInWithWindows => app.SignInWithWindows;

    public virtual Switch StaySignedIn => app.StaySignedIn;

    public Switch Sync => app.Sync;

    /// <summary>There is a profile; else the page only offers to make one.</summary>
    public virtual bool Exists => true;

    public bool IsMissing => !Exists;

    public virtual string Kept => "Kept on this PC only";

    /// <summary>Null with pretend data, as the others.</summary>
    public ICommand? Rename { get; protected init; }

    public ICommand? ChangePassword { get; protected init; }

    public ICommand? SignOut { get; protected init; }

    public ICommand? Create { get; protected init; }

    public ICommand? Delete { get; protected init; }
}

/// <summary>The profile of this PC.</summary>
internal sealed class RealProfileViewModel : ProfileViewModel
{
    private readonly IProfile _profile;

    public RealProfileViewModel(PretendApp app, SetUpParts parts, Func<string, SetUpView> setUpAt) : base(app)
    {
        _profile = parts.Profile;
        StaySignedIn = new Switch(_profile.StaysSignedIn);
        StaySignedIn.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn)) _profile.StaysSignedIn = StaySignedIn.IsOn;
        };
        var window = Dispatcher.CurrentDispatcher;
        _profile.Changed += () => window.BeginInvoke(() =>
        {
            StaySignedIn.IsOn = _profile.StaysSignedIn;
            Changed("");
        });
        Rename = new RelayCommand<DependencyObject>(from => DialogWindow.Show(from, "profile", new ProfileView { DataContext = new RenameViewModel(_profile) }, ProfileView.Size));
        ChangePassword = new RelayCommand<DependencyObject>(from => DialogWindow.Show(from, "password", new PasswordView(_profile), PasswordView.Size));
        SignOut = new RelayCommand(_profile.SignOut);
        Create = new RelayCommand<DependencyObject>(from => SetUpWindow.Show(from, setUpAt("set-up/03-create-your-profile")));
        Delete = new RelayCommand<DependencyObject>(from =>
        {
            if (AskView.Ask(from, "Delete your profile?", "Your name, ID and password are deleted. Your words and settings stay: “Forget everything it learned” in Privacy deletes the words.", "Delete")) _profile.Delete();
        });
    }

    public override bool IsReal => true;

    public override string Name => Exists ? _profile.Name : "No profile yet";

    public override string Id => _profile.Id;

    public override Switch StaySignedIn { get; }

    public override bool Exists => _profile.Exists;

    public override string Kept => Exists ? base.Kept : "It keeps your words apart from other people’s on this PC";
}

/// <summary>Another name or profile ID.</summary>
internal sealed class RenameViewModel(IProfile profile) : Observable
{
    private string _name = profile.Name, _id = profile.Id, _whyNot = "";

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value)) WhyNot = "";
        }
    }

    public string Id
    {
        get => _id;
        set
        {
            if (Set(ref _id, value)) WhyNot = "";
        }
    }

    public string WhyNot
    {
        get => _whyNot;
        private set => Set(ref _whyNot, value);
    }

    /// <summary>False: <see cref="WhyNot"/> says why not.</summary>
    public bool Save()
    {
        WhyNot = profile.Rename(Name, Id) ?? "";
        return WhyNot.Length == 0;
    }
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
