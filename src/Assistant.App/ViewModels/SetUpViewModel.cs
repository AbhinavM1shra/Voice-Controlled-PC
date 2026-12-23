using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Assistant.App.Pretend;
using Assistant.App.Screens;
using Assistant.App.SetUp;

namespace Assistant.App.ViewModels;

/// <summary>
/// Set-up: which page is open, and what its pages show. A page is made when it is first needed and then kept, so what was
/// chosen on it is still there after "Back".
/// </summary>
internal sealed class SetUpViewModel : Observable
{
    private readonly Dictionary<string, SetUpPage> _pages = [];
    private SetUpPage? _current;
    private string _newWord = "";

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
        RemoveWord = RemoveFrom.List(Words);
        LongerRequests.PropertyChanged += (_, _) => Changed(nameof(Download));
        Practice.PropertyChanged += (_, _) => Changed(nameof(Clicked));
    }

    public PretendApp App { get; }

    public string Title { get; } = $"Set up {AppInfo.Name}";

    /// <summary>The page that is open.</summary>
    public SetUpPage? Current
    {
        get => _current;
        private set => Set(ref _current, value);
    }

    /// <summary>The file name of the open page in design/ui-v8.</summary>
    public string CurrentScreen { get; private set; } = "";

    /// <summary>Opens a page by its file name. Returns false when it is not a page of set-up, or not built yet.</summary>
    public bool Open(string screen)
    {
        if (!screen.StartsWith("set-up/", StringComparison.Ordinal) || ScreenList.Find(screen) is not { IsBuilt: true }) return false;
        if (!_pages.TryGetValue(screen, out var page))
        {
            // The pages have no code of their own, so they are loaded by their file name.
            page = (SetUpPage)Application.LoadComponent(new Uri($"/Assistant.App;component/SetUp/{screen["set-up/".Length..]}.xaml", UriKind.Relative));
            page.DataContext = this;
            _pages.Add(screen, page);
        }
        CurrentScreen = screen;
        Current = page;
        return true;
    }

    public string TalkKey => App.TalkKey;

    // 02 and 03: signing in. The password itself is never here: see PasswordField.

    public string UserId { get; set; }

    public string NewName { get; set; }

    public string NewId { get; set; }

    public Switch StaySignedIn => App.StaySignedIn;

    // 04 to 07: this PC and the download

    public IReadOnlyList<Check> Checking => App.Checking;

    public IReadOnlyList<Check> Checked => App.Checked;

    /// <summary>Talking and typing is always there. Clicking the card leaves it on.</summary>
    public bool Talking
    {
        get => true;
        set => Changed();
    }

    public string TalkingDownload => App.TalkingDownload;

    public Switch LongerRequests => App.LongerRequests;

    public string LongerRequestsSize => App.LongerRequestsSize;

    public Switch FaceAndHands => App.FaceAndHands;

    public string Download => $"Download: {(LongerRequests.IsOn ? App.WholeDownload : App.TalkingDownload)}";

    public string FreeSpace => $"{App.FreeSpace} free on this PC";

    public string DownloadLeft => FormattableString.Invariant($"{App.Download.Done:0.0} of {App.Download.Total:0.0} GB, about {App.MinutesLeft} minutes left");

    public double DownloadPercent => App.Download.Done / App.Download.Total * 100;

    // 08: what it keeps. The same switches as on the page Privacy.

    public Switch KeepActivity => App.KeepActivity;

    public string KeepActivityHelp => $"So you can look back, copy text or undo. Deleted after {App.DeleteAfter.Selected}";

    public Switch KeepCorrections => App.KeepCorrections;

    public Switch KeepRecordings => App.KeepRecordings;

    public Switch HelpTrain => App.HelpTrain;

    // 09 and 10: words and apps

    public string NewWord
    {
        get => _newWord;
        set => Set(ref _newWord, value);
    }

    public ICommand AddWord { get; }

    public ObservableCollection<string> Words => App.FirstWords;

    public ICommand RemoveWord { get; }

    public IReadOnlyList<AppPick> Apps => App.FirstApps;

    // 11 to 14: permissions and tests

    public Switch AlwaysAllow => App.AlwaysAllow;

    public Switch AllowMicrophone => App.AllowMicrophone;

    public Switch AllowCamera => App.AllowCamera;

    public Switch AllowTyping => App.AllowTyping;

    public Switch StartWithWindows => App.StartWithWindows;

    public Choice Answer => App.HowToAnswer;

    public Choice Microphone => App.TestMicrophone;

    public string Language => App.Language;

    // 17 to 24: practice

    public IReadOnlyList<Check> Ready => App.Ready;

    /// <summary>The button that was "clicked" last.</summary>
    public Choice Practice { get; } = new(["Bold", "Italic", "List"], "Italic");

    public string Clicked => $"Clicked {Practice.Selected}";
}
