using Assistant.App.Pretend;

namespace Assistant.App.ViewModels;

/// <summary>Activity: what it did today, with a search and a filter.</summary>
internal sealed class ActivityViewModel : Observable
{
    private readonly PretendApp _app;
    private string _searchText = "";

    public ActivityViewModel(PretendApp app)
    {
        _app = app;
        Filter.PropertyChanged += (_, _) => Changed(nameof(Today));
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value)) Changed(nameof(Today));
        }
    }

    public Choice Filter { get; } = new("All", "Commands", "Dictation");

    /// <summary>What fits the filter and has the searched words in its title or small text.</summary>
    public IReadOnlyList<ActivityItem> Today =>
    [
        .. _app.Activity.Where(i => Filter.Selected.Name switch
        {
            "Commands" => !i.IsDictation,
            "Dictation" => i.IsDictation,
            _ => true,
        } && SettingsSearch.Fits(SearchText, i.Title, i.Help)),
    ];

    public Switch Keep => _app.KeepActivity;

    public Choice DeleteAfter => _app.DeleteAfter;
}
