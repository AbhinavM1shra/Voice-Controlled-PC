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

    /// <summary>How much the list takes on the disk; 0: it isn't kept.</summary>
    public long ActivityBytes => In(ActivityList.FileName) is { } file && new FileInfo(file) is { Exists: true } there ? there.Length : 0;

    /// <summary>Empties the list of what was said and done, its file, and what "type that again" remembers.</summary>
    public void ForgetActivity()
    {
        Activity.Clear();
        lock (_gate) _history?.Clear();
    }

    /// <summary>What holds something about the user, apart from the settings and the list of what was said: the names of the files a copy has.</summary>
    private static readonly string[] Lists = [UserVocabulary.FileName, CorrectionPairs.FileName, PersonalPhrases.FileName, AppShortNames.FileName];

    /// <summary>
    /// Forgets the words, corrections, phrases, short names, the list of what was said and done, what "type that again" remembers
    /// and the measures of head and face, and deletes their files, also those that could not be read and were kept. An engine that
    /// runs has to start again after it, because it has some of this in its memory.
    /// </summary>
    /// <returns>What could not be deleted, for the user; null: all of it is gone.</returns>
    public async Task<string?> ForgetEverythingAsync()
    {
        ForgetActivity();
        Words.Clear();
        Corrections.Clear();
        Phrases.Clear();
        Apps.Clear();
        await Saved.ConfigureAwait(false);
        if (Folder is null) return null;
        string? problem = null;
        foreach (var name in (string[])[Assistant.Vision.ProfileStore.FileName, Assistant.Understand.Assist.PlanCache.FileName, DictationHistory.FileName,
            .. ((string[])[.. Lists, ActivityList.FileName]).SelectMany(n => (string[])[n, n + ".bad"])])
        {
            try
            {
                UserFile.Patiently(() =>
                {
                    File.Delete(Path.Combine(Folder, name));
                    return true;
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = $"{name} could not be deleted. {UserFile.Why(e)}";
            }
        }
        return problem;
    }

    /// <summary>
    /// Puts the settings, the lists and the kept activity into one zip file, for the user. What is measured of head and face is not in
    /// it, and no log.
    /// </summary>
    /// <param name="settings">The program's own file with the settings.</param>
    /// <returns>Why it could not be saved; null: it is there.</returns>
    public async Task<string?> SaveCopyAsync(string to, string? settings)
    {
        await Saved.ConfigureAwait(false);
        var files = ((string?[])[settings, .. ((string[])[.. Lists, ActivityList.FileName]).Select(In)]).OfType<string>().Where(File.Exists).ToList();
        // Whole, or not at all: a file that is there already stays until then.
        var fresh = to + ".new";
        try
        {
            using (var zip = System.IO.Compression.ZipFile.Open(fresh, System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var file in files)
                {
                    using var from = UserFile.Patiently(() => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    using var into = zip.CreateEntry(Path.GetFileName(file)).Open();
                    await from.CopyToAsync(into).ConfigureAwait(false);
                }
            }
            File.Move(fresh, to, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            try
            {
                File.Delete(fresh);
            }
            catch (Exception d) when (d is IOException or UnauthorizedAccessException)
            {
            }
            return UserFile.Why(e);
        }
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
