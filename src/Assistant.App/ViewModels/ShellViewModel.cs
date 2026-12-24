using System.Windows.Input;
using Assistant.App.Cards;
using Assistant.App.Engine;
using Assistant.App.Pages;
using Assistant.App.Pretend;
using Assistant.App.SetUp;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>The main window: its menu, the page that is open, and the search.</summary>
internal sealed class ShellViewModel : Observable
{
    private readonly SettingsSearch _search;
    private readonly YourWordsViewModel _words;
    private PageItem _current;
    private bool _isMenuHidden;
    private string _searchText = "";

    /// <param name="app">Everything that is made up.</param>
    /// <param name="voice">The engine: the real one, or a pretend one.</param>
    /// <param name="look">Changes the colours of the app: the setting "Appearance".</param>
    /// <param name="live">The real settings; null with pretend data.</param>
    public ShellViewModel(PretendApp app, IVoice voice, Action<Appearance> look, LiveSettings? live = null)
    {
        App = app;
        // In the real app, what is not connected yet is turned off, and nothing is made up.
        var isReal = live is not null;
        Voice = new VoiceViewModel(voice);
        var settings = Settings = live?.Shown ?? new ConnectedSettings(app);
        settings.Appearance.PropertyChanged += (_, _) => look(Enum.Parse<Appearance>(settings.Appearance.Selected.Name));
        _words = new YourWordsViewModel(voice.YourWords);
        Version = $"Version {(isReal ? AppInfo.Version : app.Version)}";
        Groups =
        [
            new(null,
            [
                new("Home", "settings/01-home", "Icon.Home", () => Part(new HomePage { DataContext = new HomeViewModel(app, Voice, live, voice.SetUp, screen => SetUpAt!(screen), voice.Models) })),
                new("Activity", "settings/02-activity", "Icon.History", () => Part(new ActivityPage { DataContext = new ActivityViewModel(voice.Activity, settings) })),
            ]),
            new("Set it up",
            [
                new("Features", "settings/03-features", "Icon.Extension", () => Features()),
                new("General", "settings/04-general", "Icon.Tune", () => Part(new GeneralPage { DataContext = new GeneralViewModel(app, settings, live, voice.StartUp) })),
                new("Dictation", "settings/05-dictation", "Icon.Keyboard", () => Part(new DictationPage { DataContext = new DictationViewModel(app, settings, live is not null) })),
                new("Your words", YourWordsViewModel.Screens[0], "Icon.Book", () => Part(new YourWordsPage { DataContext = _words })),
                new("Face and hands", "settings/07-face-and-hands", "Icon.Smiley", () => Part(new FaceAndHandsPage { DataContext = new FaceAndHandsViewModel(settings, Voice, live, voice.Models) })),
            ]),
            new("Keep it safe",
            [
                new("Permissions", "settings/08-permissions", "Icon.Shield", () => Part(new PermissionsPage { DataContext = new PermissionsViewModel(app, voice.Permissions) })),
                new("Privacy", "settings/09-privacy", "Icon.Lock", () => Part(new PrivacyPage { DataContext = new PrivacyViewModel(app, settings, voice, live) })),
                new("Updates", "settings/10-updates", "Icon.Update", () => Part(new UpdatesPage { DataContext = new UpdatesViewModel(app, isReal ? voice : null, settings) })),
            ]),
        ];
        SetUpAt = screen =>
        {
            if (live is null || voice.SetUp is null) return new SetUpView(screen, app);
            var setUp = new RealSetUp(app, voice, live, RealSetUp.For(screen));
            return new SetUpView(setUp.StartAt(screen), setUp);
        };
        var person = voice.SetUp?.Profile;
        Profile = isReal && person is null ? null : new(Named(), "settings/11-your-profile", null, () => Part(new ProfilePage { DataContext = isReal ? new RealProfileViewModel(app, voice.SetUp!, SetUpAt) : new ProfileViewModel(app) }));
        if (person is not null)
        {
            var window = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            person.Changed += () => window.BeginInvoke(() => Profile!.Rename(Named()));
        }

        string Named() => !isReal ? app.UserName : person is { Exists: true } ? person.Name : "Your profile";

        Pages = [.. Groups.SelectMany(g => g.Pages), .. Profile is null ? [] : (PageItem[])[Profile]];
        _search = new SettingsSearch(Pages);
        foreach (var page in Pages) page.Chosen += Open;
        _current = Pages[0];
        _current.IsCurrent = true;
        ToggleMenu = new RelayCommand(() => IsMenuHidden = !IsMenuHidden);

        SettingsPage Features()
        {
            var features = new FeaturesViewModel(app, settings, voice.Parts, isReal, voice.Models);
            var page = Part(new FeaturesPage { DataContext = features });
            features.Inside = () => page;
            features.ShowFreeUp = () => Windows.Show(new CardWindow(new FreeUpCard(voice.Models, voice.Activity), wasAsked: true, settings.IsBarAtBottom));
            return page;
        }

        // What is not connected yet is turned off, and says so.
        SettingsPage Part(SettingsPage page) => isReal ? Later.TurnOffTheRest(page) : page;
    }

    /// <summary>What the pages show. The windows that open on top need it too.</summary>
    public PretendApp App { get; }

    /// <summary>Set-up at one page, by its file name in design/ui-v8: with the pretend data, or the real one.</summary>
    public Func<string, SetUpView> SetUpAt { get; }

    /// <summary>The settings on the pages. The windows that open on top need them too.</summary>
    public ConnectedSettings Settings { get; }

    /// <summary>How voice control is doing.</summary>
    public VoiceViewModel Voice { get; }

    public string Version { get; }

    public IReadOnlyList<MenuGroup> Groups { get; }

    /// <summary>The user, at the bottom of the menu; null: this copy knows nothing about people.</summary>
    public PageItem? Profile { get; }

    /// <summary>All pages, in the order of the menu.</summary>
    public IReadOnlyList<PageItem> Pages { get; }

    public PageItem Current
    {
        get => _current;
        private set => Set(ref _current, value);
    }

    public ICommand ToggleMenu { get; }

    /// <summary>The menu shows only its icons.</summary>
    public bool IsMenuHidden
    {
        get => _isMenuHidden;
        set
        {
            if (Set(ref _isMenuHidden, value)) Changed(nameof(MenuButtonName));
        }
    }

    public string MenuButtonName => IsMenuHidden ? "Show menu" : "Hide menu";

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;
            var found = _search.Find(value);
            Results = [.. found.Take(SettingsSearch.Most)];
            Changed(nameof(Results));
            Changed(nameof(HasNoResults));
        }
    }

    /// <summary>The settings that fit the search, the best first.</summary>
    public IReadOnlyList<SearchResult> Results { get; private set; } = [];

    public bool HasNoResults => Results.Count == 0;

    /// <summary>Opens a page by its file name in design/ui-v8. Returns false when it is not a page of this window.</summary>
    public bool Open(string screen)
    {
        var tab = YourWordsViewModel.Screens.ToList().IndexOf(screen);
        if (Pages.FirstOrDefault(p => p.Screen == (tab < 0 ? screen : YourWordsViewModel.Screens[0])) is not { } page) return false;
        if (tab >= 0) _words.Tab = tab;
        Open(page);
        return true;
    }

    public void Open(PageItem page)
    {
        Current = page;
        page.IsCurrent = true;
        foreach (var other in Pages) if (other != page) other.IsCurrent = false;
    }
}
