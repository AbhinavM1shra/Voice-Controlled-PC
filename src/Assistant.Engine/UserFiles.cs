using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Files;
using Assistant.Understand.Routing;

namespace Assistant.Voice;

/// <summary>
/// What the user has added and taught, and the files it is kept in (24 Dec 2026). There is one of these in a program: the
/// engine uses it, a new engine after it goes on with the same one, and so do the program's own pages. Each part is read the
/// first time it is needed. Any thread.
/// </summary>
public sealed class UserFiles
{
    private readonly Lazy<UserVocabulary> _words;
    private readonly Lazy<CorrectionPairs> _corrections;
    private readonly Lazy<PersonalPhrases> _phrases;
    private readonly Lazy<AppShortNames> _apps;
    private readonly Lazy<ActivityList> _activity;
    private readonly Lock _gate = new();
    private DictationHistory? _history;

    /// <param name="folder">Where the files are: <see cref="UserFile.DefaultFolder"/>, or another one for a test. Null: they are only in memory.</param>
    public UserFiles(string? folder)
    {
        Folder = folder is null ? null : Path.GetFullPath(folder);
        _words = new(() =>
        {
            var words = new UserVocabulary(In(UserVocabulary.FileName));
            words.Changed += OnChanged;
            return words;
        });
        _corrections = new(() =>
        {
            var corrections = new CorrectionPairs(In(CorrectionPairs.FileName));
            corrections.Changed += OnChanged;
            return corrections;
        });
        _phrases = new(() =>
        {
            var phrases = new PersonalPhrases(In(PersonalPhrases.FileName));
            phrases.Changed += OnChanged;
            return phrases;
        });
        _apps = new(() =>
        {
            var apps = new AppShortNames(In(AppShortNames.FileName));
            apps.Changed += OnChanged;
            return apps;
        });
        _activity = new(() => new ActivityList(In(ActivityList.FileName)));
    }

    public string? Folder { get; }

    /// <summary>The user's own words, and what they are heard as.</summary>
    public UserVocabulary Words => _words.Value;

    /// <summary>What the user has corrected so far.</summary>
    public CorrectionPairs Corrections => _corrections.Value;

    /// <summary>Other ways to say a command, which the user said yes to.</summary>
    public PersonalPhrases Phrases => _phrases.Value;

    /// <summary>The user's short names for apps. A change counts from the engine's next start.</summary>
    public AppShortNames Apps => _apps.Value;

    /// <summary>What was said and done. It has its own news, because it changes with every sentence.</summary>
    public ActivityList Activity => _activity.Value;

    /// <summary>Empties the list of what was said and done, its file, and what "type that again" remembers.</summary>
    public void ForgetActivity()
    {
        Activity.Clear();
        lock (_gate) _history?.Clear();
    }

    /// <summary>Something in one of them changed, by voice or by the program. Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>Done when every change so far is in its file.</summary>
    public Task Saved => Task.WhenAll(
        _words.IsValueCreated ? Words.Saved : Task.CompletedTask,
        _corrections.IsValueCreated ? Corrections.Saved : Task.CompletedTask,
        _phrases.IsValueCreated ? Phrases.Saved : Task.CompletedTask,
        _apps.IsValueCreated ? Apps.Saved : Task.CompletedTask,
        _activity.IsValueCreated ? Activity.Saved : Task.CompletedTask);

    /// <summary>The last dictations, for "type that again": the same ones for each engine, so it also works after a new start.</summary>
    internal DictationHistory HistoryFor(DictationConfig config)
    {
        lock (_gate) return _history ??= new DictationHistory(config.History, config.HistoryOnDisk ? In(DictationHistory.FileName) : null, config.HistoryDays);
    }

    /// <summary>The path of a file in <see cref="Folder"/>; null: only in memory.</summary>
    internal string? In(string name) => Folder is null ? null : Path.Combine(Folder, name);

    private void OnChanged() => Changed?.Invoke();
}
