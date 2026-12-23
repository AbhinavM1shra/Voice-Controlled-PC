using System.Windows.Input;
using Assistant.App.Pages;
using Assistant.App.Pretend;

namespace Assistant.App.ViewModels;

/// <summary>The main window: its menu, the page that is open, and the search.</summary>
internal sealed class ShellViewModel : Observable
{
    private readonly SettingsSearch _search;
    private PageItem _current;
    private bool _isMenuHidden;
    private string _searchText = "";

    public ShellViewModel(PretendApp app)
    {
        Version = $"Version {app.Version}";
        Groups =
        [
            new(null,
            [
                new("Home", "settings/01-home", "Icon.Home", () => new HomePage()),
                new("Activity", "settings/02-activity", "Icon.History", () => new ActivityPage()),
            ]),
            new("Set it up",
            [
                new("Features", "settings/03-features", "Icon.Extension", () => new FeaturesPage { DataContext = new FeaturesViewModel(app) }),
                new("General", "settings/04-general", "Icon.Tune", () => new GeneralPage()),
                new("Dictation", "settings/05-dictation", "Icon.Keyboard", () => new DictationPage()),
                new("Your words", "settings/06-your-words", "Icon.Book", () => new YourWordsPage()),
                new("Face and hands", "settings/07-face-and-hands", "Icon.Smiley", () => new FaceAndHandsPage()),
            ]),
            new("Keep it safe",
            [
                new("Permissions", "settings/08-permissions", "Icon.Shield", () => new PermissionsPage()),
                new("Privacy", "settings/09-privacy", "Icon.Lock", () => new PrivacyPage()),
                new("Updates", "settings/10-updates", "Icon.Update", () => new UpdatesPage()),
            ]),
        ];
        Profile = new(app.UserName, "settings/11-your-profile", null, () => new ProfilePage { DataContext = new ProfileViewModel(app) });
        Pages = [.. Groups.SelectMany(g => g.Pages), Profile];
        _search = new SettingsSearch(Pages);
        foreach (var page in Pages) page.Chosen += Open;
        _current = Pages[0];
        _current.IsCurrent = true;
        ToggleMenu = new RelayCommand(() => IsMenuHidden = !IsMenuHidden);
    }

    public string Version { get; }

    public IReadOnlyList<MenuGroup> Groups { get; }

    /// <summary>The person signed in, at the bottom of the menu.</summary>
    public PageItem Profile { get; }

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

    public void Open(PageItem page)
    {
        Current = page;
        page.IsCurrent = true;
        foreach (var other in Pages) if (other != page) other.IsCurrent = false;
    }
}
