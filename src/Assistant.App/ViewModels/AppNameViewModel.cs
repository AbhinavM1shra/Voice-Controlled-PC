using System.Windows.Threading;
using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>Add an app, or edit one: which app, and what to say for it. It works on a copy, so Cancel changes nothing.</summary>
internal sealed class AppNameViewModel : Observable
{
    private readonly IYourWords _lists;
    private readonly AppName? _old;
    private IReadOnlyList<string> _all = [];
    private string? _selected;
    private string _search = "", _say, _whyNot = "", _listSays = "Looking for your apps…";

    /// <param name="old">The one to change; null: a new one.</param>
    public AppNameViewModel(IYourWords lists, AppName? old)
    {
        (_lists, _old, _selected, _say) = (lists, old, old?.Name, old?.Say ?? "");
        Fill();
    }

    public string Title => _old is null ? "Add an app" : $"Edit {_old.Name}";

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value)) Show();
        }
    }

    /// <summary>The apps that fit the search.</summary>
    public IReadOnlyList<string> Found { get; private set; } = [];

    /// <summary>In place of the list, while there is none.</summary>
    public string ListSays
    {
        get => _listSays;
        private set => Set(ref _listSays, value);
    }

    public string? Selected
    {
        get => _selected;
        set
        {
            // The list says null when what was selected is no longer in it.
            if (value is null || !Set(ref _selected, value)) return;
            WhyNot = "";
            Changed(nameof(CanSave));
        }
    }

    public string Say
    {
        get => _say;
        set
        {
            if (!Set(ref _say, value)) return;
            WhyNot = "";
            Changed(nameof(CanSave));
        }
    }

    /// <summary>Why it was not saved, until something is changed.</summary>
    public string WhyNot
    {
        get => _whyNot;
        private set => Set(ref _whyNot, value);
    }

    public bool CanSave => Selected is not null && Say.Trim().Length > 0;

    /// <summary>The next or the one before in the list, for the arrow keys in the search box.</summary>
    public void Move(int by)
    {
        if (Found.Count == 0) return;
        var at = Selected is null ? -1 : Found.ToList().IndexOf(Selected);
        Selected = Found[Math.Clamp(at + by, 0, Found.Count - 1)];
    }

    /// <summary>False: <see cref="WhyNot"/> says why not.</summary>
    public async Task<bool> SaveAsync()
    {
        if (!CanSave) return false;
        var whyNot = await _lists.SetAsync(_old, new AppName(Selected!, Say.Trim()));
        WhyNot = whyNot ?? "";
        return whyNot is null;
    }

    private async void Fill()
    {
        var window = Dispatcher.CurrentDispatcher;
        var all = await _lists.InstalledAppsAsync();
        window.VerifyAccess();
        // One that is no longer there can keep its name until another app is chosen.
        _all = _selected is null || all.Contains(_selected, StringComparer.OrdinalIgnoreCase) ? all : [_selected, .. all];
        Show();
    }

    private void Show()
    {
        Found = [.. _all.Where(a => SettingsSearch.Fits(Search, a, ""))];
        ListSays = Found.Count > 0 ? "" : _all.Count == 0 ? ListSays : "No app has this name";
        // What is searched for is meant.
        if (Found.Count > 0 && (Selected is null || !Found.Contains(Selected))) Selected = Search.Trim().Length > 0 ? Found[0] : Selected;
        Changed(nameof(Found));
        Changed(nameof(Selected));
    }
}
