using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>Why set-up is open.</summary>
internal enum SetUpFor
{
    /// <summary>From the welcome to the end, or on from where it was left.</summary>
    Everything,

    /// <summary>Only signing in: set-up was finished before.</summary>
    SignIn,

    /// <summary>Only the practice, from Home.</summary>
    Practice,

    /// <summary>One page, from another page of the app.</summary>
    OnePage,
}

/// <summary>
/// Set-up that does what it says: the profile, this PC, the settings, the tests and the practice. What is chosen counts at once,
/// so leaving it in the middle loses nothing. While it is open, what is said does nothing in other windows
/// (<see cref="IVoice.Practise"/>). Use it on the window's thread.
/// </summary>
internal sealed partial class RealSetUp : SetUpViewModel, IPractises
{
    private const string Folder = "set-up/", Problems = "set-up-problems/";

    private readonly IVoice _voice;
    private readonly LiveSettings _live;
    private readonly SetUpParts _parts;
    private readonly SetUpFor _for;
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
    private readonly IDisposable _practice;
    private readonly DispatcherTimer _look;
    private string? _whyNot;
    private bool _busy, _newPassword, _ended;
    private SignIn _signIn;
    private PcLook? _pc;
    private Permissions _allows = new(Permission.Unknown, Permission.Unknown);
    private readonly Switch _stay, _keeps, _longer;

    /// <param name="app">For the few things on its pages that only the pretend data has.</param>
    public RealSetUp(PretendApp app, IVoice voice, LiveSettings live, SetUpFor why) : base(app)
    {
        (_voice, _live, _parts, _for) = (voice, live, voice.SetUp!, why);
        (UserId, NewName, NewId) = (_parts.Profile.Id, _parts.Profile.Name, _parts.Profile.Id);
        _stay = new Switch(_parts.Profile.StaysSignedIn);
        _keeps = new Switch(Settings.KeepActivity.IsOn);
        _keeps.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn)) OnKeeps();
        };
        _longer = new Switch(Settings.LongerRequests.IsOn);
        _longer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn)) OnLonger();
        };
        _practice = voice.Practise(this);
        voice.Changed += OnVoice;
        // The settings stay when this window goes, so Close takes these away again.
        foreach (var setting in Followed) setting.PropertyChanged += OnSetting;
        Settings.KeepActivity.PropertyChanged += OnKeepChanged;
        Settings.LongerRequests.PropertyChanged += OnLongerChanged;

        AddWord = new RelayCommand(() => _ = AddWordAsync());
        EnterWord = new RelayCommand(() => _ = AddWordAsync(), () => NewWord.Trim().Length > 0);
        RemoveWord = new RelayCommand<string>(word =>
        {
            if (voice.YourWords.Now.Words.FirstOrDefault(w => w.Text == word) is { } known) voice.YourWords.Remove(known);
        });
        ImportWords = new RelayCommand<DependencyObject>(from => _ = ImportAsync(from));
        AddApp = new RelayCommand<DependencyObject>(from => DialogWindow.Show(from, "app-name", new AppNameView { DataContext = new AppNameViewModel(voice.YourWords, null) }, AppNameView.Size));
        voice.YourWords.Changed += OnWords;
        ShowWords();

        ChangeMicrophone = new RelayCommand(() => Windows.OpenSettings("privacy-microphone"));
        ChangeCamera = new RelayCommand(() => Windows.OpenSettings("privacy-webcam"));
        ShowCamera = new RelayCommand(() => live.ShowCamera(!voice.Now.IsCameraShown));
        ChooseKey = new RelayCommand<DependencyObject>(from =>
        {
            DialogWindow.Show(from, "talk-key", new TalkKeyView { DataContext = new TalkKeyViewModel(Settings.TalkKey, TalkKeys.Offered()) }, TalkKeyView.Size);
            KeyWasPressed = false;
            Changed("");
        });
        voice.Models.Changed += OnModels;
        PauseOrGoOn = new RelayCommand(() =>
        {
            if (OnItsWay is not { } current) return;
            if (current.Now.State is GetState.Running or GetState.NoInternet) voice.Models.Pause(current.Model);
            else voice.Models.Get(current.Model, alsoMetered: current.Now.State == GetState.Metered);
        });
        GetFromFolder = new RelayCommand(() => _ = Safely(async () => Say(await ModelWords.GetFromFolderAsync(voice.Models, InFolder) is { Length: > 0 } why ? why : null)));
        CheckSpace = new RelayCommand(() => _ = CheckSpaceAsync());
        SayYes = new RelayCommand(() => Answered(true));
        SayNo = new RelayCommand(() => Answered(false));
        Practice.PropertyChanged += (_, _) => OnClicked();
        MeasureAgain = new RelayCommand(Measure);
        CantMakeIt = new RelayCommand(CantMake);
        // The user comes back from Windows Settings, or the page about it is open and Windows says something else now.
        _look = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _ = LookAtWindowsAsync(), _window);
        _look.Stop();
        _resume = _parts.Progress.Page;
    }

    /// <summary>Why it is open, by the page that was asked for.</summary>
    public static SetUpFor For(string screen) => screen switch
    {
        Folder + "01-welcome" => SetUpFor.Everything,
        Folder + "18-practise-a-command-waiting" => SetUpFor.Practice,
        _ => SetUpFor.OnePage,
    };

    public override bool IsReal => true;

    private ConnectedSettings Settings => _live.Shown;

    /// <summary>The password that is typed on the open page. Only asked for when a button wants it, and never kept.</summary>
    public Func<string> Password { get; set; } = () => "";

    /// <summary>Something in the window, for windows that open on top of it.</summary>
    public Func<DependencyObject?> Inside { get; set; } = () => null;

    /// <summary>Set-up is at its end, and its window can close.</summary>
    public event Action? Ended;

    // Where it was left the last time; null: it begins.
    private string? _resume;

    private bool MustSignIn => _parts.Profile is { Exists: true, IsSignedIn: false };

    /// <summary>Where to begin: at the page it was opened for, or where it was left.</summary>
    public string StartAt(string screen) => _for switch
    {
        SetUpFor.SignIn => Folder + "02-sign-in",
        SetUpFor.Everything when _resume is { } page && Screens.ScreenList.Find(page) is not null && page != Folder + "01-welcome" => MustSignIn ? Folder + "02-sign-in"
            // The profile can have been made on its own page meanwhile.
            : _parts.Profile.IsSignedIn && string.CompareOrdinal(page, Folder + "04") < 0 ? Folder + "04-checking-your-pc" : Again(page),
        _ => screen,
    };

    // These show what the check found, so it has to look first.
    private static string Again(string page) => page == Folder + "05-pc-check-done" || page == Folder + "06-choose-features" || page == Folder + "07-installing" ? Folder + "04-checking-your-pc" : page;

    /// <summary>The window has closed. What is said counts everywhere again.</summary>
    public void Close()
    {
        if (_ended) return;
        _ended = true;
        _look.Stop();
        if (_types) _voice.Dictate(false);
        EndFace(isFinished: false);
        _practice.Dispose();
        _voice.Changed -= OnVoice;
        _voice.Models.Changed -= OnModels;
        _voice.YourWords.Changed -= OnWords;
        foreach (var setting in Followed) setting.PropertyChanged -= OnSetting;
        Settings.KeepActivity.PropertyChanged -= OnKeepChanged;
        Settings.LongerRequests.PropertyChanged -= OnLongerChanged;
        Settings.ChangedAt = ConnectedSettings.InSettings;
    }

    private Setting[] Followed => [Settings.LongerRequests, Settings.FaceAndHands, Settings.Microphone, Settings.StartInTextBoxes];

    private void OnSetting(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Changed("");

    public override string WhyNot => _whyNot ?? "";

    private void Say(string? why)
    {
        _whyNot = why;
        Changed("");
    }

    // ---- From page to page --------------------------------------------------------------------------

    public override bool Go(string screen)
    {
        _ = Safely(() => GoAsync(screen));
        return true;
    }

    private async Task GoAsync(string to)
    {
        if (_busy || _ended) return; // pressed twice
        _busy = true;
        try
        {
            Say(null);
            // "Choose a folder", after a wrong file.
            if (CurrentScreen == Problems + "06-download-problem" && to == Folder + "07-installing" && !_voice.Models.CanDownload)
            {
                if (await ModelWords.GetFromFolderAsync(_voice.Models, InFolder) is { Length: > 0 } why)
                {
                    Say(why);
                    return;
                }
                if (_ended || Unfinished.Any(u => u.Now.State == GetState.WrongFile)) return; // they have changed their mind
            }
            if (await LeaveAsync(CurrentScreen, to) is not { } next || _ended) return;
            // Only this page was wanted, and what can go wrong with it.
            Show(_for == SetUpFor.OnePage && next != _first && next.StartsWith(Folder, StringComparison.Ordinal) ? MainView.Home : next);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Opens a page without leaving another one: the first, or one from the list of problems.</summary>
    public void Show(string screen)
    {
        if (screen == MainView.Home)
        {
            if (_for == SetUpFor.Everything) _parts.Progress.Finish();
            Ended?.Invoke();
            return;
        }
        _first ??= screen;
        var forward = string.CompareOrdinal(screen, CurrentScreen) >= 0;
        while (_for != SetUpFor.OnePage && IsLeftOut(screen)) screen = Next(screen, forward);
        // Nothing on this PC can run the models: that is said, and what works without them.
        if (screen == Folder + "25-face-and-hands" && _pc is { FaceAndHands.Can: false, Cameras: > 0 }) screen = CantDoIt;
        // Gone on after a new start: what the PC has is not known yet.
        if (_pc is null) screen = Again(screen);
        if (_for == SetUpFor.Practice && !IsPractice(screen))
        {
            Ended?.Invoke();
            return;
        }
        // Whoever closes it at the sign-in still goes on where they were.
        if (_for == SetUpFor.Everything && screen.StartsWith(Folder, StringComparison.Ordinal) && !(MustSignIn && _resume is not null)) _parts.Progress.At(screen);
        Settings.ChangedAt = screen;
        BeforeItOpens(screen);
        var again = Current is not null && screen == CurrentScreen;
        Open(screen);
        Changed("");
        AfterItOpened(screen);
        if (_pc is null && screen != Folder + "04-checking-your-pc" && string.CompareOrdinal(screen, Folder + "04") > 0 && screen.StartsWith(Folder, StringComparison.Ordinal)) _ = Safely(LookBehindAsync);
        // The page that is open already, with another problem: "Current" didn't change, so nobody would notice.
        if (again) OpenedAgain?.Invoke();
    }

    /// <summary>The page that was open has opened once more, such as after a second wrong password.</summary>
    public event Action? OpenedAgain;

    private bool _looksBehind;

    /// <summary>The PC and what Windows allows, without the page about them: set-up went on at a later one, or only one page is open.</summary>
    private async Task LookBehindAsync()
    {
        if (_looksBehind) return;
        _looksBehind = true;
        _allows = await (_voice.Permissions?.LookAsync() ?? Task.FromResult(_allows));
        var pc = await _parts.LookAtPc();
        if (_ended) return;
        _pc ??= pc;
        Changed("");
    }

    /// <summary>What nobody waits for must not fail without a trace, and not leave a page that says nothing.</summary>
    private async Task Safely(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception e)
        {
            _voice.Note($"  ! in set-up: {e.GetType().Name}: {e.Message}", e);
            if (!_ended) Say("That didn’t work. Try again.");
        }
    }

    private string? _first;

    /// <summary>A page where nothing can be chosen, or that is about something this PC doesn't have.</summary>
    private bool IsLeftOut(string screen) => screen[Folder.Length..] switch
    {
        "12-windows-permission-messages" => true, // answering Windows itself comes later
        "14-test-your-camera" => !Settings.FaceAndHands.IsOn || _allows.Camera is Permission.TurnedOff or Permission.BlockedByCompany || _pc is { Cameras: 0 },
        // What is turned off would only answer that it is.
        "22-practise-click-this" => !Settings.ClickThis.IsOn,
        "23-practise-dictation" => !Settings.Dictation.IsOn,
        "25-face-and-hands" => _pc is { Cameras: 0 } || _pc is not { FaceAndHands.Can: false } && !CanHaveFace,
        _ => false,
    } && screen.StartsWith(Folder, StringComparison.Ordinal);

    private static string Next(string screen, bool forward)
    {
        var all = Screens.ScreenList.All.Where(s => s.Name.StartsWith(Folder, StringComparison.Ordinal)).Select(s => s.Name).ToList();
        return all[all.IndexOf(screen) + (forward ? 1 : -1)];
    }

    private static bool IsPractice(string screen) => string.CompareOrdinal(screen, Folder + "18") >= 0 && string.CompareOrdinal(screen, Folder + "25") < 0;

    /// <summary>Does what the button of the open page stands for.</summary>
    /// <returns>The page to open; null: stay here, with the reason on the page.</returns>
    private async Task<string?> LeaveAsync(string from, string to)
    {
        var isMain = Current?.MainTo == to;
        if (IsFacePage(from)) return LeaveFace(from, to);
        switch (from)
        {
            case Folder + "01-welcome":
                // Nobody can sign in while there is no profile, and somebody who is signed in doesn't have to.
                return !_parts.Profile.Exists ? Folder + "03-create-your-profile" : _parts.Profile.IsSignedIn ? Folder + "04-checking-your-pc" : to;
            case (Folder + "02-sign-in" or Problems + "01-wrong-password") when isMain:
                _signIn = await _parts.Profile.SignInAsync(UserId, Password(), StaySignedIn.IsOn);
                if (_signIn != SignIn.Done) return Problems + "01-wrong-password";
                return AfterSignIn(to);
            case Folder + "02-sign-in" when to == Folder + "03-create-your-profile":
                _newPassword = false;
                return to;
            case Folder + "03-create-your-profile" when isMain:
                var why = _newPassword ? await _parts.Profile.SetPasswordAsync(Password()) : await _parts.Profile.CreateAsync(NewName, NewId, Password(), StaySignedIn.IsOn);
                if (why is not null)
                {
                    Say(why);
                    return null;
                }
                if (_newPassword) _parts.Profile.StaysSignedIn = StaySignedIn.IsOn;
                return AfterSignIn(to);
            case Folder + "03-create-your-profile":
                return _parts.Profile.Exists ? to : Folder + "01-welcome";
            case Problems + "02-forgot-your-password" when isMain:
                return await ForgotAsync();
            case Problems + "02-forgot-your-password":
                return Folder + "02-sign-in";
            case Folder + "05-pc-check-done" when isMain:
                ChooseRecommended();
                return Install(to);
            case Folder + "05-pc-check-done":
                return _pc is { LongerRequests.Can: false, FaceAndHands.Can: false } ? Problems + "03-not-on-this-pc" : to;
            case Problems + "03-not-on-this-pc":
                RememberWishes();
                return isMain ? Install(to) : Folder + "05-pc-check-done";
            case Folder + "06-choose-features" when isMain:
                RememberWishes();
                return Install(to);
            case Folder + "07-installing":
                return isMain ? to : Folder + "05-pc-check-done";
            case Problems + "04-not-enough-space":
                return isMain ? await WithoutSpaceAsync() : Folder + "06-choose-features";
            case Problems + "05-no-internet":
                return isMain ? to : Folder + "06-choose-features";
            case Problems + "06-download-problem":
                if (isMain && _voice.Models.CanDownload) foreach (var (model, _) in Unfinished) _voice.Models.Get(model);
                return isMain || to == Folder + "08-your-privacy" ? to : Folder + "06-choose-features";
            case Problems + "07-too-slow-on-this-pc":
                if (isMain) ChooseForSlow();
                return isMain ? _afterSlow : Folder + "17-everything-works";
            case Folder + "17-everything-works" when to != Folder + "16-hands-free" && !_saidSlow && _seconds > ShouldTake:
                (_saidSlow, _afterSlow) = (true, to);
                if (!CanUseSmaller) Slow.Options[1].IsSelected = true;
                return Problems + "07-too-slow-on-this-pc";
            case Folder + "11-permissions" when isMain:
                await LookAtWindowsAsync();
                return _allows.Microphone switch
                {
                    Permission.TurnedOff => Problems + "08-microphone-blocked",
                    Permission.BlockedByCompany => Problems + "10-blocked-by-your-company",
                    _ => to,
                };
            case Problems + "08-microphone-blocked" when isMain:
                Windows.OpenSettings("privacy-microphone");
                return null; // it moves on by itself
            case Problems + "10-blocked-by-your-company" when isMain:
                Say(Clip.Put(BlockedDetails()) ? null : "Another program is using the clipboard. Try once more.");
                return null;
            case Problems + "08-microphone-blocked" or Problems + "10-blocked-by-your-company":
                return to == Folder + "13-test-your-microphone" ? to : Folder + "11-permissions";
            case Problems + "09-camera-covered":
                return isMain ? to : to == Folder + "15-talk-key" ? to : Folder + "13-test-your-microphone";
            case Folder + "19-practise-a-command-not-heard":
                return isMain ? Folder + "18-practise-a-command-waiting" : to == Folder + "18-practise-a-command-waiting" ? Before18 : to;
            case Folder + "20-practise-a-command-done" when !isMain:
                return Folder + "18-practise-a-command-waiting";
            case Folder + "21-practise-numbers" when to == Folder + "20-practise-a-command-done":
                return Folder + "18-practise-a-command-waiting";
            case Folder + "25-face-and-hands" when isMain:
                return await BeginFaceAsync();
            default:
                return to;
        }
    }

    // Its models are on this PC, or can be got.
    private bool CanHaveFace => _pc is { FaceAndHands.IsHere: true } || _voice.Models.Of(ModelOf.FaceAndHands).IsHere || _voice.Models.CanDownload;

    private string AfterSignIn(string to)
    {
        if (_for != SetUpFor.Everything) return MainView.Home;
        var next = _resume is { } page && string.CompareOrdinal(page, to) > 0 && page.StartsWith(Folder, StringComparison.Ordinal) && Screens.ScreenList.Find(page) is not null ? Again(page) : to;
        _resume = null;
        return next;
    }

    private string Before18 => _for == SetUpFor.Practice ? MainView.Home : Folder + "17-everything-works";

    private void BeforeItOpens(string screen)
    {
        _look.Stop();
        if (IsFacePage(screen)) BeforeFaceOpens(screen);
        else EndFace(isFinished: false); // only when it was left in a way that no button does
        // What is said on this one page is typed, without "dictation mode".
        var types = screen == Folder + "23-practise-dictation";
        if (types != _types) _voice.Dictate(_types = types);
        switch (screen)
        {
            case Folder + "03-create-your-profile" when !_newPassword && _parts.Profile.Exists:
                (NewName, NewId) = ("", "");
                break;
            case Folder + "15-talk-key":
                KeyWasPressed = false;
                break;
            case Folder + "16-hands-free":
                _tappedTwice = false;
                break;
            case Folder + "13-test-your-microphone":
                (_heardWords, _hearsYou) = ("", false);
                break;
            case Folder + "14-test-your-camera":
                (_sees, _dark, _givesNothing) = (null, 0, false);
                break;
            case var page when IsPractice(page):
                StartPractice();
                break;
        }
    }

    private void AfterItOpened(string screen)
    {
        if (IsFacePage(screen)) AfterFaceOpened(screen);
        switch (screen)
        {
            case Folder + "04-checking-your-pc":
                _ = Safely(CheckPcAsync);
                break;
            case Folder + "11-permissions" or Problems + "08-microphone-blocked" or Problems + "10-blocked-by-your-company":
                _ = LookAtWindowsAsync();
                _look.Start();
                break;
            case Folder + "10-your-apps":
                _ = Safely(LookForAppsAsync);
                break;
            case Folder + "17-everything-works":
                _ = Safely(TestTypingAsync);
                _ = Safely(TimeLongerRequestsAsync);
                break;
            case Folder + "07-installing":
                OnModels();
                break;
            case Folder + "14-test-your-camera":
                _ = Safely(WaitForCameraAsync);
                break;
        }
    }

    // ---- 02 and 03: the profile ----------------------------------------------------------------------

    public override Switch StaySignedIn => _stay;

    public override string? CreateName => _parts.Profile.Exists ? null : base.CreateName;

    public override string SignInHelp => _signIn == SignIn.NotOnThisPc ? "Nobody on this PC has that profile ID. Check how it is written." : base.SignInHelp;

    public override string SignInProblem => _signIn == SignIn.NotOnThisPc ? "This profile is not on this PC." : base.SignInProblem;

    public override string CreateHeading => _newPassword ? "Set a new password" : base.CreateHeading;

    public override string CreateHelp => _newPassword ? "Windows has confirmed that it’s you." : base.CreateHelp;

    public override string CreateMain => _newPassword ? "Save" : base.CreateMain;

    public override bool IsNewProfile => !_newPassword;

    private async Task<string?> ForgotAsync()
    {
        if (!_parts.Profile.Exists) return Folder + "03-create-your-profile";
        if (Forgot.Options[0].IsSelected)
        {
            var window = Inside() is { } inside && Window.GetWindow(inside) is { } around ? new System.Windows.Interop.WindowInteropHelper(around).Handle : 0;
            if (await _parts.WindowsUser.ConfirmAsync(window, $"Confirm that it’s you, to set a new password in {AppInfo.Name}.") is { } why)
            {
                Say(why);
                return null;
            }
            (_newPassword, NewName, NewId) = (true, _parts.Profile.Name, _parts.Profile.Id);
            return Folder + "03-create-your-profile";
        }
        if (Inside() is not { } from || !AskView.Ask(from, "Start again?", "Your profile, words, fixes, phrases, short names for apps and the list in Activity are deleted. Your settings stay. This can’t be undone.", "Delete and start again")) return null;
        if (await _voice.ForgetEverythingAsync() is { } problem)
        {
            Say(problem);
            return null;
        }
        _parts.Profile.Delete();
        (_newPassword, NewName, NewId) = (false, "", "");
        return Folder + "03-create-your-profile";
    }

    // ---- 04 to 07: this PC, and what is wanted -------------------------------------------------------

    private async Task CheckPcAsync()
    {
        _pc = null;
        Changed("");
        // The page is there for a moment, or nobody could read what it does.
        var (looked, permissions, seen) = (_parts.LookAtPc(), _voice.Permissions?.LookAsync() ?? Task.FromResult(_allows), Task.Delay(ShortestCheck));
        _pc = await looked;
        _allows = await permissions;
        Changed("");
        await seen;
        if (!_ended && CurrentScreen == Folder + "04-checking-your-pc") Show(Folder + "05-pc-check-done");
    }

    /// <summary>For the tests: they don't wait.</summary>
    internal static TimeSpan ShortestCheck { get; set; } = TimeSpan.FromSeconds(1.5);

    private static string Found(int count) => count > 0 ? "Found" : "None found";

    public override IReadOnlyList<Check> Checking => _pc is { } pc
        ? [new("Icon.Computer", "Windows", pc.Windows), new("Icon.Chip", "Graphics and AI chip", pc.Chip), new("Icon.Storage", "Memory and space", $"{pc.Memory}, {pc.FreeSpace} free"), new("Icon.Camera", "Microphone and camera", pc is { Microphones: > 0, Cameras: > 0 } ? "Found" : pc.Microphones > 0 ? "No camera found" : "No microphone found")]
        : [new("Icon.Computer", "Windows", "Looking…", false), new("Icon.Chip", "Graphics and AI chip", "Looking…", false), new("Icon.Storage", "Memory and space", "Looking…", false), new("Icon.Camera", "Microphone and camera", "Looking…", false)];

    public override double CheckingPercent => _pc is null ? 40 : 100;

    public override string PcHeading => _pc switch
    {
        { Talking.Can: false } => "This PC can’t run it",
        { LongerRequests.Can: true, FaceAndHands.Can: true } => base.PcHeading,
        _ => "This PC can run most of it",
    };

    public override string PcHelp => _pc switch
    {
        { Talking: { Can: false, WhyNot: { } why } } => $"{why}.",
        { LongerRequests.Can: false, FaceAndHands.Can: false } => "Talking and typing work. Longer requests and face and hands need another PC.",
        { LongerRequests: { Can: false, WhyNot: { } why } } => $"Everything but longer requests. {why}.",
        { FaceAndHands: { Can: false, WhyNot: { } why } } => $"Everything but face and hands. {why}.",
        _ => base.PcHelp,
    };

    public override IReadOnlyList<Check> Checked => _pc is not { } pc ? [] :
    [
        new("Icon.Computer", "Windows", pc.Windows), new("Icon.Chip", "Graphics and AI chip", pc.Chip), new("Icon.Storage", "Memory", pc.Memory), new("Icon.Storage", "Free space", pc.FreeSpace),
        new("Icon.Mic", "Microphone", Found(pc.Microphones), pc.Microphones > 0, pc.Microphones == 0), new("Icon.Camera", "Camera", Found(pc.Cameras), pc.Cameras > 0),
    ];

    /// <summary>
    /// The card. It is chosen already, and one click takes it away: on 24 Dec 2026 that most likely turned longer requests off for three days, and nobody
    /// noticed. So the setting follows it only after a question.
    /// </summary>
    public override Switch LongerRequests => _longer;

    private void OnLonger()
    {
        if (_longer.IsOn) Settings.LongerRequests.IsOn = true;
        // Outside of this event, because it opens a window that asks.
        else if (Settings.LongerRequests.IsOn) _window.BeginInvoke(() =>
        {
            if (_longer.IsOn || !Settings.LongerRequests.IsOn) return; // chosen again meanwhile, or turned off elsewhere
            if (Inside() is { } from && AskView.Ask(from, "Turn off longer requests?", "Then only short commands work. You can turn them on again in Features.", "Turn them off")) Settings.LongerRequests.IsOn = false;
            else _longer.IsOn = true;
        });
    }

    // It can also be changed in the main window, by the PC check and on the pages about too little space or a slow PC, where it is a choice of its own.
    private void OnLongerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _longer.IsOn = Settings.LongerRequests.IsOn;

    // The card has a tick when it is chosen, and one click more takes it away: then it says what that means.
    public override string LongerRequestsHelp => Settings.LongerRequests.IsOn ? base.LongerRequestsHelp : "Off: only short commands will work";

    public override Switch FaceAndHands => Settings.FaceAndHands;

    private string SizeOf(PcFeature? feature) => feature switch
    {
        null => "",
        { IsHere: true, Size: { } size } => $"On this PC, {FeaturesViewModel.Size(size)}",
        { IsHere: true } => "On this PC",
        { Size: { } size } when _voice.Models.CanDownload => FeaturesViewModel.Size(size),
        _ => Later.Words,
    };

    public override string TalkingDownload => SizeOf(_pc?.Talking);

    public override string LongerRequestsSize => SizeOf(_pc?.LongerRequests);

    public override string FaceAndHandsSize => SizeOf(_pc?.FaceAndHands);

    public override string LongerRequestsWhyNot => _pc is { LongerRequests: { Can: false, WhyNot: { } why } } ? why : "";

    public override string FaceAndHandsWhyNot => _pc is { FaceAndHands: { Can: false, WhyNot: { } why } } ? why : "";

    public override string LongerRequestsLocked => LongerRequestsWhyNot;

    public override string FaceAndHandsLocked => FaceAndHandsWhyNot;

    public override string FreeSpace => _pc is { } pc ? $"{pc.FreeSpace} free on this PC" : "";

    public override string LittleSpace => FreeSpace;

    /// <summary>What is wanted and not here. Nothing is downloaded yet, so it says that.</summary>
    private IEnumerable<(string Name, PcFeature Feature)> Wanted
    {
        get
        {
            if (_pc is not { } pc) yield break;
            yield return ("Talking and typing", pc.Talking);
            if (Settings.LongerRequests.IsOn && CanLongerRequests) yield return ("Longer requests", pc.LongerRequests);
            if (FaceAndHands.IsOn && CanFaceAndHands) yield return ("Face and hands", pc.FaceAndHands);
        }
    }

    public override string Download => Wanted.All(w => w.Feature.IsHere) ? "Everything you chose is on this PC"
        : !_voice.Models.CanDownload ? "Some of it is not on this PC yet" : $"Download: {FeaturesViewModel.Size(Wanted.Zip(WantedModels, (w, m) => w.Feature.IsHere ? 0 : ModelWords.Missing(_voice.Models.Of(m))).Sum())}";

    public override string TalkingOnly => Download;

    // ---- Getting them ---------------------------------------------------------------------------------------

    /// <summary>With the smaller version of longer requests: it was chosen for want of space, or is all that runs here.</summary>
    private bool _smaller;

    private ModelOf LongerModel => _smaller || _pc is { LongerRequests.OnlySmaller: true } ? ModelOf.LongerRequestsSmaller : ModelOf.LongerRequests;

    private IEnumerable<ModelOf> WantedModels => Wanted.Select(w => w.Name switch { "Talking and typing" => ModelOf.Talking, "Longer requests" => LongerModel, _ => ModelOf.FaceAndHands });

    /// <summary>What is wanted and on its way, or stuck.</summary>
    private IEnumerable<(ModelOf Model, Getting Now)> Unfinished => WantedModels.Select(m => (Model: m, Now: _voice.Models.Of(m).Getting)).Where(m => m.Now is not null).Select(m => (m.Model, m.Now!));

    private (ModelOf Model, Getting Now)? OnItsWay => Unfinished.OrderBy(m => m.Now.State == GetState.Running ? 0 : 1).Select(m => ((ModelOf, Getting)?)m).FirstOrDefault();

    /// <summary>Begins to get what is missing, after a yes when it is large. Nothing can be got yet when there is no place for it.</summary>
    /// <returns>The page to open; null: the user has changed their mind.</returns>
    private string? Install(string to)
    {
        var models = _voice.Models;
        var missing = Wanted.Zip(WantedModels, (w, m) => (w.Feature.IsHere, Model: m)).Where(w => !w.IsHere).Select(w => w.Model).ToList();
        if (missing.Count == 0) return to;
        if (!models.CanDownload)
        {
            // What was being copied from a folder goes on, now that there is room for it.
            foreach (var model in missing.Where(m => models.Of(m).Getting is { State: GetState.NoSpace })) models.Get(model, alsoMetered: false);
            return to;
        }
        if (_pc is { } pc && (pc.Talking.OnlySpace || Settings.LongerRequests.IsOn && pc.LongerRequests.OnlySpace)) return Problems + "04-not-enough-space";
        var metered = false;
        if (Inside() is { } from)
        {
            if (ModelWords.MayGet(from, models, missing.Sum(m => ModelWords.Missing(models.Of(m))), Settings.AskBigDownloads) is not { } may) return null;
            metered = may;
        }
        foreach (var model in missing) models.Get(model, metered);
        return to;
    }

    private void OnModels() => _window.BeginInvoke(() =>
    {
        if (_ended) return;
        // Each trouble has a page of its own, and the way back is by itself.
        var stuck = Unfinished.Select(u => (GetState?)u.Now.State).FirstOrDefault(state => state is GetState.NoInternet or GetState.NoSpace or GetState.WrongFile);
        var page = stuck switch { GetState.NoInternet => "05-no-internet", GetState.NoSpace => "04-not-enough-space", GetState.WrongFile => "06-download-problem", _ => null };
        if (CurrentScreen == Folder + "07-installing" && page is not null) Show(Problems + page);
        else if (CurrentScreen == Problems + "05-no-internet" && page is null) Show(Folder + "07-installing");
        else Changed("");
    });

    public override string DownloadName => OnItsWay is { Model: var model } ? ModelWords.Name(model) : "";

    public override string DownloadPausedName => $"{DownloadName}: paused";

    public override double DownloadPercent => OnItsWay?.Now.Percent ?? 0;

    public override string DownloadLeft => OnItsWay is { Now: var now } ? ModelWords.Says(now) : "";

    public override string DownloadSaved => OnItsWay is { Now: var now } ? $"{ModelWords.Of(now)} saved" : "";

    public override string PauseName => OnItsWay switch { { Now.State: GetState.Paused } => "Go on", { Now.State: GetState.Metered } => "Get it anyway", { Now.State: GetState.Failed } => "Try again", _ => "Pause" };

    // 04: not enough room

    private long MissingSpace => Unfinished.Where(u => u.Now.State == GetState.NoSpace).Select(u => u.Now.Missing).DefaultIfEmpty(0).Max();

    public override string SpaceMissing => MissingSpace > 0 ? $"You need {FeaturesViewModel.Size(MissingSpace)} more space" : "You need more space";

    public override string SpaceNeeded => _pc is { LongerRequests: { OnlySpace: true, WhyNot: { } why } } ? $"{why}. Choose what to do." : "Choose what to do.";

    public override string SmallerVersion => $"{FeaturesViewModel.Size(_voice.Models.Of(ModelOf.LongerRequestsSmaller).Bytes)}. A little less accurate with long requests";

    public override string OtherDrive => "You choose a folder";

    private async Task CheckSpaceAsync()
    {
        Say(null);
        _pc = await _parts.LookAtPc();
        if (_ended) return;
        if (_pc is { Talking.OnlySpace: false, LongerRequests.OnlySpace: false })
        {
            if (Install(Folder + "07-installing") is { } next) Show(next);
        }
        else Say($"There is still not enough. {_pc.FreeSpace} are free.");
    }

    private async Task<string?> WithoutSpaceAsync()
    {
        var models = _voice.Models;
        if (Space.Options[1].IsSelected)
        {
            if (Files.Folder("Where to keep the models") is not { } folder) return null;
            if (await models.MoveAsync(folder) is { } why)
            {
                Say(why);
                return null;
            }
            _pc = await _parts.LookAtPc();
        }
        else if (Space.Options[2].IsSelected)
        {
            Settings.LongerRequests.IsOn = false;
            RememberWishes();
        }
        else _smaller = true;
        foreach (var model in WantedModels) if (!models.Of(model).IsHere) models.Get(model);
        return Folder + "07-installing";
    }

    // 07: too slow

    /// <summary>Two short questions take 1.6 seconds on the PC that the app was made on.</summary>
    internal const double ShouldTake = 5;

    private double? _seconds;
    private bool _saidSlow;
    private string _afterSlow = "";

    private async Task TimeLongerRequestsAsync()
    {
        if (Settings.LongerRequests.IsOn) _seconds = await _voice.TimeLongerRequestAsync() ?? _seconds;
        Changed("");
    }

    public override string TestTook => FormattableString.Invariant($"The test took {_seconds ?? 0:0} seconds. It should take under {ShouldTake:0}.");

    public override bool CanUseSmaller => _voice.Models.CanDownload || _voice.Models.Of(ModelOf.LongerRequestsSmaller).IsHere;

    private void ChooseForSlow()
    {
        if (Slow.Options[2].IsSelected) Settings.LongerRequests.IsOn = false;
        else if (Slow.Options[0].IsSelected && _voice.Models is { CanDownload: true } models) models.SwitchTo(ModelOf.LongerRequestsSmaller);
    }

    private void ChooseRecommended()
    {
        // Only what the check has found out. Without a result the switch stays as it is: until 27 Dec 2026 it went off then, and nothing said so.
        if (_pc is { } pc) Settings.LongerRequests.IsOn = pc.LongerRequests.Can;
        // The camera is only turned on by somebody who wants that: it has a page of its own at the end.
        RememberWishes();
    }

    private void RememberWishes()
    {
        if (!CanLongerRequests) Settings.LongerRequests.IsOn = false;
        if (!CanFaceAndHands) Settings.FaceAndHands.IsOn = false;
        _parts.Progress.Want([.. ((bool On, string Name)[])[(Settings.LongerRequests.IsOn, "longerRequests"), (FaceAndHands.IsOn, "faceAndHands")] is var all ? all.Where(w => w.On).Select(w => w.Name) : []]);
    }

    // The one with the bar is not in the list, too.
    public override IReadOnlyList<Line> Installing => [.. Wanted.Zip(WantedModels, (w, model) => (w.Name, Here: w.Feature.IsHere || _voice.Models.Of(model).IsHere, _voice.Models.Of(model).Getting, Model: model))
        .Where(w => CurrentScreen != Folder + "07-installing" || OnItsWay is not { Model: var shown } || shown != w.Model)
        .Select(w => w.Here ? new Line($"{w.Name}: ready") : w.Getting is { } getting ? new Line($"{w.Name}: {ModelWords.Says(getting)}", IsProblem: getting.State is GetState.WrongFile or GetState.Failed or GetState.NoSpace, IsWaiting: getting.State is not (GetState.WrongFile or GetState.Failed or GetState.NoSpace))
            : new Line($"{w.Name}: not on this PC.{(_voice.Models.CanDownload ? "" : $" {ModelWords.DownloadsLater}")}", IsProblem: true))];

    // The speech model first: without it nothing works.
    private List<ModelOf> InFolder => [.. Wanted.Zip(WantedModels).Where(w => !w.First.Feature.IsHere && ModelWords.NeedsFolder(_voice.Models, w.Second)).Select(w => w.Second)];

    public override bool CanGetFromFolder => InFolder.Count > 0;

    // The same folder would only give the same wrong file.
    public override string AgainName => _voice.Models.CanDownload ? base.AgainName : "Choose a folder";

    private bool AllHere => Wanted.Zip(WantedModels, (w, model) => w.Feature.IsHere || _voice.Models.Of(model).IsHere).All(here => here);

    public override string InstallingHeading => AllHere ? "It’s all here" : HasDownload ? base.InstallingHeading : "Not everything is here yet";

    /// <summary>The speech model is on this PC. Without it nothing works.</summary>
    private bool IsTalkingHere => _voice.Models.Of(ModelOf.Talking).IsHere;

    public override string InstallingHelp => !AllHere && !HasDownload && !IsTalkingHere ? $"It can’t hear you without “{ModelWords.Name(ModelOf.Talking)}”." : AllHere ? "Nothing more has to be downloaded." : HasDownload ? base.InstallingHelp : "You can carry on. What is here works.";

    public override string InstallingRemark => "You can change what you use at any time, in Features.";

    // ---- 08 to 10: what it keeps, words and apps ------------------------------------------------------

    /// <summary>The tick box. The setting follows it, but turning it off deletes the file, so that asks first, as on the page Activity.</summary>
    public override Switch KeepActivity => _keeps;

    private void OnKeeps()
    {
        if (_keeps.IsOn) Settings.KeepActivity.IsOn = true;
        // Outside of this event, because it opens a window that asks.
        else if (Settings.KeepActivity.IsOn) _window.BeginInvoke(() =>
        {
            if (_keeps.IsOn || !Settings.KeepActivity.IsOn) return; // ticked again meanwhile, or turned off elsewhere
            if (Inside() is { } from && ActivityViewModel.AskToStop(from, "in Activity")) Settings.KeepActivity.IsOn = false;
            else _keeps.IsOn = true;
        });
    }

    // It can also be changed in the main window, which stays open behind this one.
    private void OnKeepChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _keeps.IsOn = Settings.KeepActivity.IsOn;

    public override string KeepActivityHelp => $"So you can look back or copy text. Deleted after {Settings.DeleteAfter.Selected}";

    public override Switch KeepCorrections => Settings.LearnNames;

    public override string KeepCorrectionsHelp => "Learns a name after you correct it the same way twice";

    public override string WelcomeRemark => "You can close this at any time, and finish it later.";

    public override bool IgnoresOthers => Settings.IgnoreOthers.IsOn;

    // With the switch on the page Dictation the design's words are true.
    private bool StartsItself => Settings.StartInTextBoxes.IsOn;

    public override string HowToDictate => StartsItself ? base.HowToDictate : "Say “dictation mode”, and talk into any text box";

    public override bool HasWords => _words.Count > 0;

    public override string ImportHelp => "A text or CSV file, one word on each line";

    private readonly ObservableCollection<string> _words = [];

    public override ObservableCollection<string> Words => _words;

    private async Task AddWordAsync()
    {
        var word = NewWord.Trim();
        if (word.Length == 0) return;
        Say(await _voice.YourWords.AddAsync(new Word(word)));
        if (_whyNot is null) NewWord = "";
    }

    private void OnWords() => _window.BeginInvoke(ShowWords);

    private void ShowWords()
    {
        // The last one last, as it was typed.
        var now = _voice.YourWords.Now.Words.Reverse().Select(w => w.Text).ToList();
        foreach (var gone in _words.Except(now).ToList()) _words.Remove(gone);
        foreach (var added in now.Except(_words).ToList()) _words.Add(added);
        Changed(nameof(HasWords));
        ShowTicks();
    }

    private async Task ImportAsync(DependencyObject from)
    {
        if (Files.Open("Import a list", "Lists of words|*.txt;*.csv;*.xlsx;*.hexwords|All files|*.*") is not { } path) return;
        var list = await _voice.YourWords.ReadAsync(path);
        if (list.Problem is not null)
        {
            Say(list.Problem);
            return;
        }
        var view = new ImportViewModel(list);
        DialogWindow.Show(from, "bring-in-a-list", new ImportView { DataContext = view }, ImportView.Size);
        if (view.IsWanted) _voice.YourWords.Add(list.New);
    }

    /// <summary>What most people use, in this order, each with a word that is easier to say. Only those that are on this PC are shown.</summary>
    private static readonly (string App, string Say, string Color)[] Common =
    [
        ("Microsoft Edge", "browser", "#0b6a5b"), ("Google Chrome", "browser", "#0b6a5b"), ("Firefox", "browser", "#0b6a5b"), ("Outlook (classic)", "mail", "#005eb0"), ("Outlook", "mail", "#005eb0"),
        ("Word", "documents", "#394edb"), ("Excel", "sheets", "#1e8757"), ("Microsoft Teams", "chat", "#6d35e0"), ("PowerPoint", "slides", "#8f4e00"),
    ];

    private IReadOnlyList<AppPick> _apps = [];

    public override IReadOnlyList<AppPick> Apps => _apps;

    /// <summary>Looks for them once for each opening of the page: asking for the apps also raises that the lists have changed.</summary>
    private async Task LookForAppsAsync()
    {
        var installed = await _voice.YourWords.InstalledAppsAsync();
        if (_ended) return;
        // With two browsers it isn't known which is the user's own, so each of them can be chosen.
        _apps = [.. Common.Where(c => installed.Contains(c.App, StringComparer.OrdinalIgnoreCase)).Select(c => new AppPick(new AppName(c.App, c.Say, c.Color), false)).Take(6)];
        foreach (var pick in _apps) pick.Use.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn) && !_showing) _ = PickAsync(pick);
        };
        Changed(nameof(Apps));
        ShowTicks();
    }

    private void ShowTicks()
    {
        _showing = true;
        foreach (var pick in _apps) pick.Use.IsOn = _voice.YourWords.Now.Apps.Any(a => a.Name == pick.App.Name && a.Say == pick.App.Say);
        _showing = false;
    }

    private bool _showing;

    private async Task PickAsync(AppPick pick)
    {
        if (pick.Use.IsOn) Say(await _voice.YourWords.SetAsync(null, new AppName(pick.App.Name, pick.App.Say)));
        else if (_voice.YourWords.Now.Apps.FirstOrDefault(a => a.Name == pick.App.Name && a.Say == pick.App.Say) is { } known) _voice.YourWords.Remove(known);
        ShowTicks();
    }

    // ---- 11: what Windows allows -----------------------------------------------------------------------

    public override PermissionState MicrophoneState => new(_allows.Microphone, "To hear you", "Turned off in Windows, so it can’t hear you");

    public override PermissionState CameraState => new(_allows.Camera, "Only for face and hands. No images are saved", "Turned off in Windows. Your voice works without it");

    public override string OtherApps => _allows.IsAdministrator ? base.OtherApps : "Not in windows that run as administrator";

    public override Switch StartWithWindows => _startUp ??= _voice.StartUp is { } start ? new StartUpSwitch(start) : base.StartWithWindows;

    private Switch? _startUp;

    public override string AllowMain => "Next";

    public override string AllowHeading => _allows.Microphone is Permission.TurnedOff or Permission.BlockedByCompany ? "Windows doesn’t let it hear you" : "What Windows lets it do";

    public override string AllowHelp => "Windows has a switch for the microphone and one for the camera.";

    private async Task LookAtWindowsAsync()
    {
        if (_voice.Permissions is not { } windows) return;
        var now = await windows.LookAsync();
        if (_ended) return;
        (_startUp as StartUpSwitch)?.Look();
        if (now == _allows) return;
        _allows = now;
        Changed("");
        if (CurrentScreen == Problems + "08-microphone-blocked" && now.Microphone == Permission.Allowed) Show(Folder + "13-test-your-microphone");
    }

    private Switch? _microphoneAccess;

    // Windows has two switches, and says only whether both are on.
    public override Switch MicrophoneAccess => (_microphoneAccess is { } known && known.IsOn == (_allows.Microphone == Permission.Allowed) ? known : _microphoneAccess = new Switch(_allows.Microphone == Permission.Allowed));

    public override Switch DesktopApps => MicrophoneAccess;

    public override IReadOnlyList<Check> Blocked =>
    [
        Of("Icon.Mic", "Microphone", _allows.Microphone), Of("Icon.Camera", "Camera", _allows.Camera),
    ];

    private static Check Of(string icon, string title, Permission permission) => permission switch
    {
        Permission.BlockedByCompany => new(icon, title, "Blocked by your company", false, true),
        Permission.TurnedOff => new(icon, title, "Turned off in Windows", false, true),
        _ => new(icon, title, "Allowed"),
    };

    /// <summary>For the people who can change it: what to allow, and nothing about the user.</summary>
    private string BlockedDetails() => string.Join(Environment.NewLine,
    [
        $"{AppInfo.Name} {AppInfo.Version} (a desktop app) needs:",
        .. _allows.Microphone == Permission.BlockedByCompany ? (string[])["- the microphone: group policy \"Let Windows apps access the microphone\" (LetAppsAccessMicrophone) must not be \"Force Deny\""] : [],
        .. _allows.Camera == Permission.BlockedByCompany ? (string[])["- the camera, for gestures: group policy \"Let Windows apps access the camera\" (LetAppsAccessCamera) must not be \"Force Deny\""] : [],
        "Sound and pictures stay on this PC and are not saved.",
    ]);

    // ---- 13 to 17: the tests ---------------------------------------------------------------------------

    public override string TalkKey => _voice.Now.TalkKey;

    public override Choice Microphone => Settings.Microphone;

    private readonly double[] _levels = [.. Enumerable.Repeat(Lowest, Bars)];
    private const int Bars = 21;
    private const double Lowest = 6, Highest = 56;
    private bool _hearsYou, _heardOnce, _tappedTwice, _isHeld;
    private string _heardWords = "";

    public override DoubleCollection? Levels => [.. _levels];

    public override bool HearsYou => _hearsYou;

    public override string HeardWords => _heardWords.Length > 0 ? $"Heard “{_heardWords}”"
        : _voice.Now.State switch
        {
            VoiceState.Starting => "It is still starting. This takes a few seconds.",
            VoiceState.CantHear or VoiceState.Failed or VoiceState.Broken => _voice.Now.Words,
            _ => _voice.Now.HandsFree ? "Say “hello”." : $"Hold {TalkKey} and say “hello”.",
        };

    void IPractises.OnLevel(double decibels) => _window.BeginInvoke(DispatcherPriority.Background, () =>
    {
        if (_ended || CurrentScreen != Folder + "13-test-your-microphone") return;
        Array.Copy(_levels, 1, _levels, 0, Bars - 1);
        _levels[^1] = Lowest + (Highest - Lowest) * Math.Clamp((decibels + 60) / 50, 0, 1);
        Changed(nameof(Levels));
    });

    void IPractises.OnKey(bool isHeld, bool handsFree) => _window.BeginInvoke(() =>
    {
        if (_ended) return;
        if (isHeld) KeyWasPressed = true;
        if (handsFree && CurrentScreen == Folder + "16-hands-free") _tappedTwice = true;
        _isHeld = isHeld;
        Changed("");
    });

    void IPractises.OnHeard(Heard heard) => _window.BeginInvoke(() =>
    {
        if (!_ended) OnHeard(heard);
    });

    /// <summary>The key arrived on this page.</summary>
    private bool KeyWasPressed { get; set; }

    public override bool KeyWorks => KeyWasPressed;

    public override string KeyHelp => KeyWasPressed ? "" : _voice.Now.State == VoiceState.Starting ? "It is still starting. This takes a few seconds." : $"Waiting for {TalkKey}. If nothing happens, choose another key.";

    public override string TalkKeyPlace => Settings.TalkKey.Selected.Id == "RightShift" ? base.TalkKeyPlace : "While it is on, this key only talks.";

    public override BarState HandsFreeState => _voice.Now.HandsFree ? BarState.Listening : BarState.Done;

    public override string HandsFreeTitle => _voice.Now.HandsFree ? "Listening" : "Not listening";

    public override string HandsFreeHelp => _voice.Now.HandsFree ? base.HandsFreeHelp : $"Tap {TalkKey} twice to turn hands-free on";

    public override bool HasTappedTwice => _tappedTwice;

    private (bool Face, bool Hand, double Light)? _sees;
    private int _dark;

    /// <summary>A picture this dark is a covered camera, and not an evening.</summary>
    internal const double Black = 0.02, TooDark = 0.12;

    void IPractises.OnCamera(bool face, bool hand, double light) => _window.BeginInvoke(() =>
    {
        if (!_ended && IsFacePage(CurrentScreen))
        {
            OnFaceCamera(face, hand, light);
            return;
        }
        if (_ended || CurrentScreen != Folder + "14-test-your-camera") return;
        // For three seconds, because a camera that has just opened is black for a moment.
        _dark = light < Black ? _dark + 1 : 0;
        if (_dark >= 12)
        {
            Show(Problems + "09-camera-covered");
            return;
        }
        var changes = _sees is not { } before || before.Face != face || before.Hand != hand || before.Light < TooDark != light < TooDark;
        _sees = (face, hand, light);
        if (changes) Changed("");
    });

    public override string CameraSays => _sees is not null ? "" : _voice.Now.State switch
    {
        VoiceState.Failed or VoiceState.Broken => _voice.Now.Words,
        _ when _givesNothing => "The camera gives no picture. Close other apps that use it, or go on without it.",
        _ => "The camera is starting. This takes a few seconds.",
    };

    private bool _givesNothing;

    /// <summary>With a new start of voice control the first picture can take a while. The tests don't wait so long.</summary>
    internal static TimeSpan LongestCamera { get; set; } = TimeSpan.FromSeconds(25);

    private async Task WaitForCameraAsync()
    {
        await Task.Delay(LongestCamera);
        if (_ended || _sees is not null || CurrentScreen != Folder + "14-test-your-camera") return;
        _givesNothing = true;
        Changed("");
    }

    public override IReadOnlyList<Line> CameraLines => _sees is not { } sees ? [] :
    [
        new(sees.Face ? "Face found" : "No face yet", IsWaiting: !sees.Face), new(sees.Hand ? "Hand found" : "No hand yet. Hold one up", IsWaiting: !sees.Hand),
        new(sees.Light < TooDark ? "Too dark. Turn a light on" : "Enough light", sees.Light < TooDark),
    ];

    public override string ShowCameraName => _voice.Now.IsCameraShown ? "Hide the picture" : "Show the picture";

    public override string ChooseMain => Wanted.All(w => w.Feature.IsHere) || !_voice.Models.CanDownload ? "Next" : base.ChooseMain;

    public override bool HasDownload => OnItsWay is not null;

    private const string TestSentence = "This is a test.";

    private string _typed = "";
    private bool? _typingWorks;

    public override string TypedTest
    {
        get => _typed;
        set => _typed = value;
    }

    private async Task TestTypingAsync()
    {
        (_typed, _typingWorks) = ("", null);
        Changed("");
        // The box has the keyboard once the page is drawn.
        await _window.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(300);
        if (_ended || CurrentScreen != Folder + "17-everything-works") return;
        var tried = await _voice.TryTypingAsync(TestSentence);
        // What counts is what is in the box.
        for (var i = 0; tried == true && i < 20 && !_typed.Contains(TestSentence, StringComparison.Ordinal); i++) await Task.Delay(100);
        _typingWorks = tried is null ? null : _typed.Contains(TestSentence, StringComparison.Ordinal);
        Changed("");
    }

    public override IReadOnlyList<Check> Ready
    {
        get
        {
            var now = _voice.Now;
            var starting = now.State == VoiceState.Starting || now.IsRestarting;
            return
            [
                _heardOnce ? new("Icon.Mic", "Microphone", "Heard you") : starting ? new("Icon.Mic", "Microphone", "Still starting", false)
                    : now.State == VoiceState.CantHear ? new("Icon.Mic", "Microphone", "Gives no sound", false, true)
                    : now.State is VoiceState.Failed or VoiceState.Broken ? new("Icon.Mic", AppInfo.Name, IsTalkingHere ? "Didn’t start" : "Its speech model is missing", false, true) : new("Icon.Mic", "Microphone", "Not tried yet", false),
                .. Settings.FaceAndHands.IsOn ? (Check[])[_allows.Camera switch
                {
                    Permission.Allowed => new("Icon.Camera", "Camera", "Allowed"),
                    Permission.Unknown => new("Icon.Camera", "Camera", "Not known yet", false),
                    _ => new("Icon.Camera", "Camera", "Turned off in Windows", false, true),
                }] : [],
                KeyWasPressed ? new("Icon.Computer", "Talk key", $"{TalkKey} works") : new("Icon.Computer", "Talk key", $"{TalkKey}, not tried yet", false),
                _typingWorks switch
                {
                    true => new("Icon.File", "Typing", "Typed a test sentence"),
                    false => new("Icon.File", "Typing", "The test sentence did not arrive", false, true),
                    _ => new("Icon.File", "Typing", "Not tried", false),
                },
                Settings.LongerRequests.IsOn ? new("Icon.Download", "Longer requests", OnItsWay is { Now: var getting } ? ModelWords.Says(getting) : _pc is null ? "Not known yet" : !_pc.LongerRequests.IsHere && !_voice.Models.Of(LongerModel).IsHere ? "Not on this PC yet" : "On this PC", OnItsWay is null && (_pc is { LongerRequests.IsHere: true } || _voice.Models.Of(LongerModel).IsHere)) : new("Icon.Download", "Longer requests", "Off", false),
            ];
        }
    }

    private bool AllGood => Ready.All(r => r.IsDone || r.Result is "Off");

    public override string ReadyHeading => AllGood ? base.ReadyHeading : Ready.Any(r => r.IsProblem) ? "Something doesn’t work yet" : "Nearly there";

    public override string ReadyHelp => AllGood ? "“Check again” on Home looks at all this once more, whenever you like." : "You can go on, and come back to it later. “Check again” on Home looks once more.";

    public override string ReadyRemark => _typingWorks == true ? "The app typed the sentence in the box, to try it." : "";

    // ---- 18 to 24: practice ---------------------------------------------------------------------------

    private bool _types;
    private string _says = "", _heard = "", _did = "";
    private bool _clicked, _saidYes, _saidNo;
    private string _text = "";
    private IReadOnlyList<Line> _tidied = [];

    private void StartPractice()
    {
        (_says, _saidYes, _saidNo, _text, _tidied) = ("", false, false, "", []);
        Practice.Select(Practice.Options[0].Name);
        _clicked = false;
    }

    private void OnHeard(Heard heard)
    {
        (_heardOnce, _hearsYou, _heardWords) = (true, true, heard.Text);
        switch (CurrentScreen)
        {
            case Folder + "18-practise-a-command-waiting" or Folder + "19-practise-a-command-not-heard":
                (_heard, _did) = (heard.Text, heard.What);
                Show(Folder + (heard.Kind == HeardKind.Opens ? "20-practise-a-command-done" : "19-practise-a-command-not-heard"));
                return;
            case Folder + "21-practise-numbers":
                if (heard.Kind == HeardKind.ShowsNumbers) _says = "Now say the number that is on one of these buttons.";
                else if (heard.Kind == HeardKind.Clicks) Clicks(heard);
                else _says = $"Heard “{heard.Text}”. Try “show numbers”, and then a number.";
                break;
            case Folder + "22-practise-click-this":
                if (heard.Kind == HeardKind.Clicks) Clicks(heard);
                else _says = $"Heard “{heard.Text}”. Rest the mouse on a button, and say “click this”.";
                break;
            case Folder + "23-practise-dictation":
                if (heard.Kind == HeardKind.Types) 
                {
                    (_tidied, _says) = (Tidy(heard.Text, heard.What), "");
                    // Else voice control types it itself, into the box that has the keyboard.
                    if (!_voice.Acts) _text = heard.What;
                }
                // Then only the box itself makes it type.
                else if (StartsItself) _says = $"Heard “{heard.Text}”. That wasn’t typed. Put the cursor in the box, and say a whole sentence.";
                else _says = $"Heard “{heard.Text}”. That is a command. Say a whole sentence, such as the one above.";
                break;
            case Folder + "24-practise-saying-yes":
                if (heard.Kind is HeardKind.Yes or HeardKind.No) Answered(heard.Kind == HeardKind.Yes);
                else _says = $"Heard “{heard.Text}”. Say “yes” or “no”.";
                break;
        }
        Changed("");
    }

    // With --no-act nothing is clicked, but it was right all the same.
    private void Clicks(Heard heard)
    {
        if (Practice.Options.Any(o => o.Name == heard.What)) Practice.Select(heard.What);
        (_clicked, _says) = (true, "");
    }

    private void OnClicked()
    {
        if (CurrentScreen is not (Folder + "21-practise-numbers" or Folder + "22-practise-click-this")) return;
        _clicked = true;
        Changed("");
    }

    private void Answered(bool yes)
    {
        (_saidYes, _saidNo, _says) = (yes, !yes, "");
        Changed("");
    }

    /// <summary>What the tidying did, seen from the words that were said and those that were typed.</summary>
    internal static IReadOnlyList<Line> Tidy(string said, string typed)
    {
        static string[] Words(string text) => text.ToLowerInvariant().Split([' ', ',', '.', '?', '!'], StringSplitOptions.RemoveEmptyEntries);
        var (before, after) = (Words(said), Words(typed));
        var lines = new List<Line>();
        if (((string[])["um", "uh", "er"]).FirstOrDefault(filler => before.Contains(filler) && !after.Contains(filler)) is { } gone) lines.Add(new($"Left out “{gone}”"));
        var days = CultureInfo.InvariantCulture.DateTimeFormat.DayNames;
        if (days.FirstOrDefault(d => before.Contains(d.ToLowerInvariant()) && !after.Contains(d.ToLowerInvariant())) is { } old && days.FirstOrDefault(d => after.Contains(d.ToLowerInvariant())) is { } kept) lines.Add(new($"Kept {kept}, not {old}"));
        if (typed.EndsWith('.') && !said.TrimEnd().EndsWith('.')) lines.Add(new("Added the full stop"));
        if (lines.Count == 0) lines.Add(new("Typed as you said it"));
        return lines;
    }

    public override string CommandSubheading => _voice.Now.HandsFree ? "Just say it." : base.CommandSubheading;

    public override BarState CommandState => _isHeld || _voice.Now.HandsFree ? BarState.Listening : BarState.Done;

    public override string CommandTitle => _isHeld || _voice.Now.HandsFree ? "Listening" : _voice.Now.State == VoiceState.Starting ? "Starting…" : "Ready";

    public override string CommandHelp => _isHeld ? "Let go when you finish" : _voice.Now.State == VoiceState.Starting ? "This takes a few seconds" : _voice.Now.HandsFree ? "Say “open Word”" : $"Hold {TalkKey} to talk";

    public override string NotHeardHelp => _heard.Length > 0 ? $"Heard “{_heard}”. Nothing was done" : "Nothing was done";

    public override string DoneHeading => _did.Length > 0 ? $"That opens {char.ToUpper(_did[0], CultureInfo.CurrentCulture)}{_did[1..]}" : "That works";

    public override string DoneHelp => "This is practice, so nothing was opened. It works for any app on your PC.";

    public override string DoneTitle => DoneHeading;

    public override string DoneHeard => $"Heard “{_heard}”";

    public override string PracticeSays => _says;

    public override bool HasClicked => _clicked;

    public override IReadOnlyList<string?> Badges => [null, null, null];

    public override string NumbersToSay => "“Show numbers”, then a number";

    public override string PracticeText
    {
        get => _text;
        set => _text = value;
    }

    public override IReadOnlyList<Line> Tidied => _tidied;

    public override bool HasTidied => _tidied.Count > 0 || HasPracticeSays;

    // It only types in dictation mode, which this page turns on, or the text box.
    public override string DictationHelp => StartsItself ? "It tidies up as it types. In other apps too, put the cursor in a text box and just talk." : "It tidies up as it types. In other apps, say “dictation mode” first, and “command mode” after it.";

    public override string TryAgainHelp => _voice.Now.HandsFree ? "Say it once more, a little slower." : base.TryAgainHelp;

    public override string AskHelp => "It asks like this before it clicks Send. This one is only practice.";

    public override string AskSays => _saidYes ? "You said yes. In a real email it would click Send now." : _saidNo ? "You said no, so nothing is sent." : base.AskSays;

    private void OnVoice() => _window.BeginInvoke(() =>
    {
        if (!_ended) Changed("");
    });
}
