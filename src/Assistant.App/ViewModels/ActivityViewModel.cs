using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Dialogs;
using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>Activity: what was said and done, by day, with a search and a filter.</summary>
internal sealed class ActivityViewModel : Observable
{
    /// <summary>So many lines are drawn at first, and with each "Show more". The search looks at all of them.</summary>
    public const int AtOnce = 100;

    private readonly IActivity _activity;
    private readonly ConnectedSettings _settings;
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
    private string _searchText = "", _saveSays = "";
    private int _most = AtOnce;
    private int _looks;
    private bool _waits, _hasMore;

    public ActivityViewModel(IActivity activity, ConnectedSettings settings)
    {
        (_activity, _settings) = (activity, settings);
        Filter.PropertyChanged += (_, _) => Again();
        ShowMore = new RelayCommand(() =>
        {
            _most += AtOnce;
            Look();
        });
        if (!activity.IsPretend)
        {
            Save = new RelayCommand(SaveList);
            DeleteAll = new RelayCommand<DependencyObject>(from =>
            {
                if (AskView.Ask(from, "Delete all of it?", DeleteWords, "Delete")) activity.DeleteAll();
            });
            // "Today" becomes "Yesterday" while the page is open.
            var day = DateTime.Today;
            new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) =>
            {
                if (day == DateTime.Today) return;
                day = DateTime.Today;
                Look();
            }, _window).Start();
        }
        activity.Changed += OnChanged;
        Look();
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value)) Again();
        }
    }

    public Choice Filter { get; } = new("All", "Commands", "Dictation");

    /// <summary>What fits the filter and the search. There is always one day, also when it is empty.</summary>
    public ObservableCollection<ActivityDay> Days { get; } = [];

    /// <summary>There are more lines than are drawn.</summary>
    public bool HasMore
    {
        get => _hasMore;
        private set => Set(ref _hasMore, value);
    }

    public ICommand ShowMore { get; }

    /// <summary>What went wrong with the file, for the top of the page; usually nothing.</summary>
    public string Problem => _activity.Problem ?? "";

    public Switch Keep => _settings.KeepActivity;

    public Choice DeleteAfter => _settings.DeleteAfter;

    /// <summary>Null with pretend data.</summary>
    public ICommand? Save { get; }

    /// <summary>How saving went, in place of the row's small text.</summary>
    public string SaveSays
    {
        get => _saveSays;
        private set => Set(ref _saveSays, value);
    }

    /// <summary>Null with pretend data.</summary>
    /// <summary>Said before that, also on the card "Free up space".</summary>
    public const string DeleteWords = "The list is emptied, and “type that again” forgets what you dictated. This can’t be undone.";

    public ICommand? DeleteAll { get; }

    /// <summary>Lines are about to come at the top. The page keeps what is being read where it is.</summary>
    public event Action? Changing;

    public event Action? HasChanged;

    /// <summary>The page is scrolled down.</summary>
    public Func<bool> IsReading { get; set; } = () => false;

    /// <summary>The line at the top now.</summary>
    private string? First => Days.FirstOrDefault()?.Rows.FirstOrDefault()?.Item.Id;

    /// <summary>The last change was new lines above the others.</summary>
    public bool IsNewsAtTheTop { get; private set; }

    /// <summary>The user has used the switch. Turning it off deletes the file, so it asks first.</summary>
    /// <returns>What the switch is now.</returns>
    public bool SetKeep(DependencyObject from, bool on)
    {
        if (!on && Save is not null && !AskToStop(from, "here")) return Keep.IsOn;
        Keep.IsOn = on;
        return on;
    }

    /// <summary>The question before the list is turned off, and so deleted. Set-up has a tick box for it, too.</summary>
    /// <param name="where">Where the user still sees what was said since the start.</param>
    internal static bool AskToStop(DependencyObject from, string where) =>
        AskView.Ask(from, "Stop keeping this list?", $"The list on this PC is deleted. What you said since the app was opened stays {where} until you quit.", "Delete the list");

    // With every sentence there is news, and the window may be hidden: one look for all that came meanwhile.
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _waits, true)) return;
        _window.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Volatile.Write(ref _waits, false);
            Look();
            Changed(nameof(Problem));
        });
    }

    /// <summary>The user looks for something else: from the top again.</summary>
    private void Again()
    {
        _most = AtOnce;
        Look();
    }

    private async void Look()
    {
        var look = ++_looks;
        var (text, kind) = (SearchText, Filter.Selected.Name);
        // The list of 90 days can have tens of thousands of lines, and the window goes on meanwhile.
        var found = _activity.IsPretend ? Find() : await Task.Run(Find);
        if (look != _looks) return; // there is another one already
        // While the user reads further down nothing goes at the end for what comes at the top.
        if (First is { } first && IsReading() && found.FindIndex(l => l.Id == first) is var more and > 0) _most += more;
        HasMore = found.Count > _most;
        Show([.. found.Take(_most)]);

        List<ActivityLine> Find() =>
        [
            .. _activity.Now.Where(l => kind switch
            {
                "Commands" => !l.IsDictation,
                "Dictation" => l.IsDictation,
                _ => true,
            } && SettingsSearch.Fits(text, l.Did, l.Text.Length > 0 ? $"{l.Help} {l.Text}" : l.Help)),
        ];
    }

    private void Show(IReadOnlyList<ActivityLine> lines)
    {
        var first = First;
        IsNewsAtTheTop = first is not null && lines.Count > 0 && lines[0].Id != first && lines.Any(l => l.Id == first);
        Changing?.Invoke();
        var hint = SearchText.Trim().Length > 0 || Filter.Selected != Filter.Options[0] || _activity.IsPretend ? "Nothing found" : "Nothing here yet";
        var days = lines.GroupBy(l => l.At.Date).Select(g => (Day: g.Key, Lines: g.ToList())).ToList();
        if (days.Count == 0) days.Add((DateTime.Today, []));
        for (var i = Days.Count - 1; i >= 0; i--)
            if (!days.Any(d => d.Day == Days[i].Date)) Days.RemoveAt(i);
        for (var i = 0; i < days.Count; i++)
        {
            if (i == Days.Count || Days[i].Date != days[i].Day) Days.Insert(i, new ActivityDay(days[i].Day));
            Days[i].Follow(days[i].Lines, hint);
        }
        HasChanged?.Invoke();
    }

    private async void SaveList()
    {
        if (Files.Save("Save what it did", "What I said and did", "CSV file, for Excel|*.csv") is not { } path) return;
        var whyNot = await _activity.SaveAsync(path);
        SaveSays = whyNot ?? $"Saved as {Path.GetFileName(path)}";
    }
}

/// <summary>What was said and done on one day.</summary>
internal sealed class ActivityDay(DateTime date) : Observable
{
    private string _title = "", _hint = "";

    public DateTime Date => date;

    /// <summary>"Today", "Yesterday", "Monday 21 December".</summary>
    public string Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    /// <summary>In place of the lines when there are none.</summary>
    public string Hint
    {
        get => _hint;
        private set => Set(ref _hint, value);
    }

    public ObservableCollection<ActivityRow> Rows { get; } = [];

    public void Follow(IReadOnlyList<ActivityLine> lines, string hint)
    {
        (Title, Hint) = (TitleOf(date, DateTime.Today), hint);
        Rows.Follow(lines, l => l.Id, l => new ActivityRow(l));
    }

    // The app is in English, whatever Windows speaks.
    internal static string TitleOf(DateTime day, DateTime today) => (today - day).Days switch
    {
        0 => "Today",
        1 => "Yesterday",
        _ => day.ToString(day.Year == today.Year ? "dddd d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture),
    };
}
