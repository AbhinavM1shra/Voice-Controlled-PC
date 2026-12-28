using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>
/// Set-up: which page is open, and what its pages show. A page is made when it is first needed and then kept, so what was
/// chosen on it is still there after "Back". This one has the pretend data of the design; <see cref="RealSetUp"/> does what the
/// pages say.
/// </summary>
internal partial class SetUpViewModel : Observable
{
    // The folders in design/ui-v8, and ours with the same file names.
    private static readonly (string Design, string Ours)[] Folders = [("set-up/", "SetUp"), ("set-up-problems/", "SetUpProblems"), ("face-and-hands/", "FaceSetUp")];

    private readonly Dictionary<string, SetUpPage> _pages = [];
    private SetUpPage? _current;
    private string _newWord = "";

    /// <summary>The pages do what they say. Then some have lines that the design doesn't.</summary>
    public virtual bool IsReal => false;

    public bool IsPretend => !IsReal;

    public SetUpViewModel(PretendApp app)
    {
        App = app;
        (UserId, NewName, NewId) = (app.UserId, app.UserName, app.UserId);
        AddWord = new RelayCommand(() =>
        {
            var word = NewWord.Trim();
            if (word.Length > 0 && !Words.Contains(word, StringComparer.OrdinalIgnoreCase)) Words.Add(word);
            NewWord = "";
        });
        EnterWord = new RelayCommand(() => AddWord.Execute(null), () => NewWord.Trim().Length > 0);
        RemoveWord = RemoveFrom.List(app.FirstWords);
        // The real one has lists and switches of its own, which are not there yet.
        if (IsReal) return;
        LongerRequests.PropertyChanged += (_, _) => Changed(nameof(Download));
        Practice.PropertyChanged += (_, _) => Changed(nameof(Clicked));
        MicrophoneAccess.PropertyChanged += (_, _) => MoveOnWhenAllowed();
        DesktopApps.PropertyChanged += (_, _) => MoveOnWhenAllowed();
    }

    public PretendApp App { get; }

    /// <summary>A button at the bottom, or a page that moves on by itself, wants this screen. False: that is no page of set-up.</summary>
    public virtual bool Go(string screen) => Open(screen);

    /// <summary>It is the grey button at the right that is pressed now, such as "Not now". On one page both lead to the same place.</summary>
    public bool IsLeftByOther { get; set; }

    public string Title { get; } = $"Set up {AppInfo.Name}";

    /// <summary>The page that is open.</summary>
    public SetUpPage? Current
    {
        get => _current;
        private set => Set(ref _current, value);
    }

    /// <summary>The file name of the open page in design/ui-v8.</summary>
    public string CurrentScreen { get; private set; } = "";

    /// <summary>Opens a page by its file name. Returns false when it is not a page of set-up.</summary>
    public bool Open(string screen)
    {
        if (Folders.FirstOrDefault(f => screen.StartsWith(f.Design, StringComparison.Ordinal)) is not { Design: { } folder, Ours: { } ours } || ScreenList.Find(screen) is null) return false;
        if (!_pages.TryGetValue(screen, out var page))
        {
            // The pages have no code of their own, so they are loaded by their file name.
            page = (SetUpPage)Application.LoadComponent(new Uri($"/Assistant.App;component/{ours}/{screen[folder.Length..]}.xaml", UriKind.Relative));
            page.DataContext = this;
            _pages.Add(screen, page);
        }
        CurrentScreen = screen;
        Current = page;
        return true;
    }

    public virtual string TalkKey => App.TalkKey;

    /// <summary>On the welcome page, as the next one.</summary>
    public virtual string WelcomeRemark => "Set-up happens once. After this, it starts by itself.";

    /// <summary>It leaves out other people's voices.</summary>
    public virtual bool IgnoresOthers => true;

    public virtual string HowToDictate => "Put the cursor in a text box and just talk";

    /// <summary>Why something typed or chosen on the page was not taken; empty: it was.</summary>
    public virtual string WhyNot => "";

    // 02 and 03: signing in. The password itself is never here: see PasswordField.

    public string UserId { get; set; }

    /// <summary>The words of the button that makes a profile; null: there is one already.</summary>
    public virtual string? CreateName => "Create a profile";

    public virtual string SignInHelp => "That password isn’t right. Check Caps Lock and try again.";

    public virtual string SignInProblem => "The ID and password don’t match.";

    /// <summary>Page 03 makes a profile, or takes a new password for the one there is.</summary>
    public virtual string CreateHeading => "Create your profile";

    public virtual string CreateHelp => "It works without the internet. No email needed.";

    public virtual string CreateMain => "Create";

    public virtual bool IsNewProfile => true;

    /// <summary>Under the box for the password.</summary>
    public string PasswordHint => "This keeps your words apart from other people’s on this PC. Anyone who can use your Windows account can still open the files.";

    public string NewName { get; set; }

    public string NewId { get; set; }

    public virtual Switch StaySignedIn => App.StaySignedIn;

    // 04 to 07: this PC and the download

    public virtual IReadOnlyList<Check> Checking => App.Checking;

    public virtual double CheckingPercent => 40;

    public virtual string PcHeading => "This PC can run everything";

    public virtual string PcHelp => "Use what we recommend, or choose for yourself.";

    public virtual IReadOnlyList<Check> Checked => App.Checked;

    /// <summary>Talking and typing is always there. Clicking the card leaves it on.</summary>
    public bool Talking
    {
        get => true;
        set => Changed();
    }

    public virtual string TalkingDownload => App.TalkingDownload;

    public virtual Switch LongerRequests => App.LongerRequests;

    public virtual string LongerRequestsSize => App.LongerRequestsSize;

    public virtual string LongerRequestsHelp => "“Tell Rahul I’m running late” in one go";

    /// <summary>Why this PC can't have it; empty: it can.</summary>
    public virtual string LongerRequestsWhyNot => "";

    public bool CanLongerRequests => LongerRequestsWhyNot.Length == 0;

    public bool CanNotLongerRequests => !CanLongerRequests;

    public virtual Switch FaceAndHands => App.FaceAndHands;

    public virtual string FaceAndHandsSize => "Included";

    public virtual string FaceAndHandsWhyNot => "";

    public bool CanFaceAndHands => FaceAndHandsWhyNot.Length == 0;

    public bool CanNotFaceAndHands => !CanFaceAndHands;

    /// <summary>The features and whether they are ready; empty with pretend data, where the page has lines of its own.</summary>
    public virtual IReadOnlyList<Line> Installing => [];

    public virtual string InstallingHeading => "Getting it ready";

    public virtual string InstallingHelp => "Carry on while this finishes. It only downloads once.";

    public virtual string InstallingRemark => "If the internet drops, it carries on from the same place.";

    /// <summary>The coloured button under the features.</summary>
    public virtual string ChooseMain => "Install";

    /// <summary>What is being downloaded.</summary>
    public virtual string DownloadName => "Longer requests";

    public virtual string DownloadPausedName => "Longer requests: paused";

    public virtual string PauseName => "Pause";

    /// <summary>Null with pretend data.</summary>
    public ICommand? PauseOrGoOn { get; protected init; }

    /// <summary>In the real app: asks for a folder that has the models. Null with pretend data.</summary>
    public ICommand? GetFromFolder { get; protected init; }

    public virtual bool CanGetFromFolder => false;

    /// <summary>After a file that was not what it should be.</summary>
    public virtual string AgainName => "Download it again";

    /// <summary>"I’ve made space, check again".</summary>
    public ICommand? CheckSpace { get; protected init; }

    /// <summary>Something is being downloaded.</summary>
    public virtual bool HasDownload => true;

    public virtual string Download => $"Download: {(LongerRequests.IsOn ? App.WholeDownload : App.TalkingDownload)}";

    public virtual string FreeSpace => $"{App.FreeSpace} free on this PC";

    public virtual string DownloadLeft => FormattableString.Invariant($"{App.Download.Done:0.0} of {App.Download.Total:0.0} GB, about {App.MinutesLeft} minutes left");

    public virtual double DownloadPercent => App.Download.Done / App.Download.Total * 100;

    // 08: what it keeps. The same switches as on the page Privacy.

    public virtual Switch KeepActivity => App.KeepActivity;

    public virtual string KeepActivityHelp => $"So you can look back, copy text or undo. Deleted after {App.DeleteAfter.Selected}";

    public virtual Switch KeepCorrections => App.KeepCorrections;

    public virtual string KeepCorrectionsHelp => "So it makes the same mistake less often";

    public Switch KeepRecordings => App.KeepRecordings;

    public Switch HelpTrain => App.HelpTrain;

    // 09 and 10: words and apps

    public string NewWord
    {
        get => _newWord;
        set => Set(ref _newWord, value);
    }

    public ICommand AddWord { get; protected init; }

    /// <summary>The Enter key in the box. It adds a word only when there is one.</summary>
    public ICommand EnterWord { get; protected init; }

    public virtual ObservableCollection<string> Words => App.FirstWords;

    public ICommand RemoveWord { get; protected init; }

    /// <summary>Null with pretend data. The same goes for the other commands here that only the real pages have.</summary>
    public virtual bool HasWords => true;

    public virtual string ImportHelp => "A text or Excel file, one word on each line";

    public ICommand? ImportWords { get; protected init; }

    public virtual IReadOnlyList<AppPick> Apps => App.FirstApps;

    public ICommand? AddApp { get; protected init; }

    // 11 to 14: permissions and tests

    public Switch AlwaysAllow => App.AlwaysAllow;

    public Switch AllowMicrophone => App.AllowMicrophone;

    public Switch AllowCamera => App.AllowCamera;

    public Switch AllowTyping => App.AllowTyping;

    public virtual Switch StartWithWindows => App.StartWithWindows;

    /// <summary>What Windows says; with pretend data the page has tick boxes instead.</summary>
    public virtual PermissionState MicrophoneState => new(Permission.Allowed, "To hear you", "");

    public virtual PermissionState CameraState => new(Permission.Allowed, "Only for face and hands. No images are saved", "");

    public virtual string OtherApps => "So it can do what you say";

    public ICommand? ChangeMicrophone { get; protected init; }

    public ICommand? ChangeCamera { get; protected init; }

    public virtual string AllowMain => "Allow";

    public virtual string AllowHeading => "Allow these once";

    public virtual string AllowHelp => "Then it starts by itself, with no questions next time.";

    public Choice Answer => App.HowToAnswer;

    public virtual Choice Microphone => App.TestMicrophone;

    /// <summary>The heights of the sound bars; null: the design's.</summary>
    public virtual DoubleCollection? Levels => null;

    /// <summary>It heard the user.</summary>
    public virtual bool HearsYou => true;

    /// <summary>The words it heard, or what to do while it heard none; empty: the page doesn't say.</summary>
    public virtual string HeardWords => "";

    public virtual string CameraHelp => "Sit so your face and one hand are in the frame.";

    public virtual IReadOnlyList<Line> CameraLines => [];

    /// <summary>In place of those lines while there are none.</summary>
    public virtual string CameraSays => "";

    public bool HasCameraSays => CameraSays.Length > 0;

    public ICommand? ShowCamera { get; protected init; }

    public virtual string ShowCameraName => "Show";

    public virtual bool KeyWorks => true;

    /// <summary>What to do while the key has not been seen; empty with pretend data.</summary>
    public virtual string KeyHelp => "";

    public bool HasKeyHelp => KeyHelp.Length > 0;

    public virtual string TalkKeyPlace => "The key on the right of your keyboard. Left Shift still works as normal.";

    public ICommand? ChooseKey { get; protected init; }

    public virtual BarState HandsFreeState => BarState.Listening;

    public virtual string HandsFreeTitle => "Listening";

    public virtual string HandsFreeHelp => $"Hands-free is on. Tap {TalkKey} twice to stop";

    /// <summary>A line that hands-free really went on; false with pretend data.</summary>
    public virtual bool HasTappedTwice => false;

    public string Language => App.Language;

    // 17 to 24: practice

    public virtual IReadOnlyList<Check> Ready => App.Ready;

    public virtual string ReadyHeading => "Everything works";

    public virtual string ReadyHelp => "Next time it checks all this quietly and just starts.";

    public virtual string ReadyRemark => "You can start now. Longer requests turn on when the download finishes.";

    /// <summary>The box that a test sentence is typed into.</summary>
    public virtual string TypedTest
    {
        get => "";
        set { }
    }

    // The status bar that is drawn on the pages 18 to 20, and what was heard.

    public virtual BarState CommandState => BarState.Listening;

    public virtual string CommandTitle => "Listening";

    public virtual string CommandHelp => "Let go when you finish";

    public virtual string CommandSubheading => $"Hold {TalkKey} and say it.";

    public virtual string TryAgainHelp => "Hold the key a moment before you start talking.";

    public virtual string NotHeardHelp => "Heard “open wood”. Nothing was done";

    public virtual string DoneHeading => "You opened Word";

    public virtual string DoneHelp => "That works for any app on your PC.";

    public virtual string DoneTitle => "Opened Word";

    public virtual string DoneHeard => "Heard “open Word”";

    /// <summary>What was said last on the pages 21 to 24, and what to try; empty: nothing yet, or pretend data.</summary>
    public virtual string PracticeSays => "";

    public bool HasPracticeSays => PracticeSays.Length > 0;

    /// <summary>The numbers on the three buttons. In the real app voice control puts its own on every button of the window.</summary>
    public virtual IReadOnlyList<string?> Badges => ["1", "2", "3"];

    public virtual string NumbersToSay => "“Show numbers”, then “two”";

    /// <summary>It was right, so the page says it with a tick.</summary>
    public virtual bool HasClicked => true;

    public virtual string PracticeText
    {
        get => "Let’s meet Friday at 3:30.";
        set { }
    }

    public virtual string DictationHelp => "Talk the way you normally do. It tidies up as it types.";

    /// <summary>There is something to say under the box.</summary>
    public virtual bool HasTidied => true;

    /// <summary>What it tidied up in the sentence.</summary>
    public virtual IReadOnlyList<Line> Tidied => [];

    public virtual string AskHelp => "This clicks Send in Mail. The button is outlined on your screen.";

    public ICommand? SayYes { get; protected init; }

    public ICommand? SayNo { get; protected init; }

    /// <summary>What to do, or what the answer did.</summary>
    public virtual string AskSays => "Say “yes” or “no”";

    /// <summary>The button that was "clicked" last.</summary>
    public Choice Practice { get; } = new(["Bold", "Italic", "List"], "Italic");

    public virtual string Clicked => $"Clicked {Practice.Selected}";

    // The problems

    public Choice Forgot => App.ForgotPassword;

    public virtual string TalkingOnly => $"Download: {App.TalkingDownload}";

    public virtual string LittleSpace => $"{App.LittleSpace} free on this PC";

    public virtual string LongerRequestsLocked => "Needs an Intel graphics chip and 16 GB of memory";

    public virtual string FaceAndHandsLocked => "Needs an Intel graphics or AI chip";

    public virtual string SpaceMissing => $"You need {App.SpaceMissing} more space";

    public virtual string SpaceNeeded => $"Longer requests need {App.LongerRequestsSize}. Choose what to do.";

    public virtual string SmallerVersion => $"{App.SmallerVersionSize}. A little less accurate with long requests";

    public virtual string OtherDrive => App.OtherDrive;

    public Choice Space => App.NoSpace;

    public virtual string DownloadSaved => FormattableString.Invariant($"{App.Download.Done:0.0} of {App.Download.Total:0.0} GB saved");

    public virtual string TestTook => $"The test took {App.TestSeconds.Took} seconds. It should take under {App.TestSeconds.Should}.";

    public Choice Slow => App.TooSlow;

    /// <summary>There is a smaller version to go to.</summary>
    public virtual bool CanUseSmaller => true;

    public virtual Switch MicrophoneAccess => App.WindowsMicrophone;

    public virtual Switch DesktopApps => App.WindowsDesktopApps;

    public virtual IReadOnlyList<Check> Blocked => App.Blocked;

    // "This page moves on by itself once they're on."
    private void MoveOnWhenAllowed()
    {
        if (!IsReal && CurrentScreen == "set-up-problems/08-microphone-blocked" && MicrophoneAccess.IsOn && DesktopApps.IsOn) Open("set-up/13-test-your-microphone");
    }
}

/// <summary>A line with a tick, or with a warning.</summary>
/// <param name="IsWaiting">It is neither: not done yet, and nothing is wrong.</param>
internal sealed record Line(string Text, bool IsProblem = false, bool IsWaiting = false);
