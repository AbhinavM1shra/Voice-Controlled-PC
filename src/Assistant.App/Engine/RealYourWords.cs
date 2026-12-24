using Assistant.Understand;
using Assistant.Understand.Commands;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Files;
using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>The files with the user's words, corrections and phrases, which the engine uses at the same time. They are read and changed on other threads, one thing after another.</summary>
internal sealed class RealYourWords : IYourWords
{
    private readonly UserFiles _files;
    private readonly Action<string> _note;
    private readonly Lock _gate = new();
    /// <summary>The commands. They are read once, the first time they are needed.</summary>
    private readonly Lazy<UnderstandData> _data = new(() => UnderstandData.Load());
    /// <summary>The apps on this PC. They are looked for once, and again when the user is about to choose one.</summary>
    private Lazy<AppIndex> _apps;
    private readonly Func<AppIndex> _look;
    private Task _work = Task.CompletedTask;
    private YourLists _now = YourLists.Empty;
    private bool _looks;

    /// <param name="note">Gets what went wrong.</param>
    /// <param name="apps">Looks for the apps on this PC. The tests have their own.</param>
    public RealYourWords(UserFiles files, Action<string> note, Func<AppIndex>? apps = null)
    {
        (_files, _note, _look) = (files, note, apps ?? AppIndex.Scan);
        _apps = new Lazy<AppIndex>(_look);
        files.Changed += Look;
        Look();
    }

    public YourLists Now => Volatile.Read(ref _now);

    public event Action? Changed;

    public Task<string?> AddAsync(Word word) => DoAsync(() =>
    {
        var (term, why) = WordRules.Check(word.Text, Sounds(word));
        if (term is null) return why;
        if (_files.Words.Add(term.Term, term.SoundsLike)) return null;
        return _files.Words.Terms.Any(t => t.Term.Equals(term.Term, StringComparison.OrdinalIgnoreCase)) ? $"“{term.Term}” is in your list already." : $"Your list is full: {UserVocabulary.MaxTerms} words.";
    });

    public Task<string?> ChangeAsync(string text, Word word) => DoAsync(() =>
    {
        var (term, why) = WordRules.Check(word.Text, Sounds(word));
        if (term is null) return why;
        return _files.Words.Edit(text, term.Term, term.SoundsLike) ? null
            : _files.Words.Terms.Any(t => t.Term.Equals(text, StringComparison.OrdinalIgnoreCase)) ? $"“{term.Term}” is in your list already." : $"“{text}” is no longer in your list.";
    });

    public void Remove(Word word) => Do(() => _files.Words.Remove(word.Text));

    public void Learn(Correction correction) => Do(() =>
    {
        _files.Words.Add(correction.Right, [correction.Wrong], learned: true);
        _files.Corrections.Forget(correction.Right, correction.Wrong);
    });

    public void Forget(Correction correction) => Do(() => _files.Corrections.Forget(correction.Right, correction.Wrong));

    public void Undo(Correction fix) => Do(() => _files.Words.RemoveSpelling(fix.Right, fix.Wrong));

    public void Remove(Phrase phrase) => Do(() => _files.Phrases.Remove(phrase.Say));

    public Task<IReadOnlyList<string>> InstalledAppsAsync()
    {
        // Again each time: one may have been installed since.
        var apps = new Lazy<AppIndex>(_look);
        lock (_gate) _apps = apps;
        Look();
        return Task.Run<IReadOnlyList<string>>(() => [.. apps.Value.Names.Order(StringComparer.CurrentCultureIgnoreCase)]);
    }

    public Task<string?> SetAsync(AppName? old, AppName now) => DoAsync(() =>
    {
        var before = old is null ? null : _files.Apps.All.FirstOrDefault(n => n.App == old.Name && n.Say == old.Say);
        if (AppNameRules.WhyNot(now.Say, now.Name, _files.Apps.All.Where(n => n != before), Apps, _data.Value) is { } why) return why;
        _files.Apps.Set(before, new AppShortName(now.Name, now.Say.Trim()));
        return null;
    });

    public void Remove(AppName app) => Do(() => _files.Apps.Remove(new AppShortName(app.Name, app.Say)));

    private AppIndex Apps
    {
        get
        {
            Lazy<AppIndex> apps;
            lock (_gate) apps = _apps;
            // It can take seconds, and the window's thread takes the lock, too.
            return apps.Value;
        }
    }

    // Not one after another with the rest: a file can be on a slow drive.
    public Task<WordList> ReadAsync(string path) => Task.Run(() =>
    {
        try
        {
            var (terms, unusable) = WordFiles.Read(path);
            var (add, left) = WordRules.Check(terms, _files.Words.Terms);
            return new WordList([.. add.Select(AsWord)], [.. unusable.Concat(left).Select(l => new LeftOut(l.Text, l.Why))],
                terms.Count == 0 && unusable.Count == 0 ? "There are no words in this file." : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new WordList([], [], UserFile.Why(e));
        }
    });

    public void Add(IReadOnlyList<Word> words) => Do(() =>
    {
        // From the last one up, so that they are in the list in the file's order.
        foreach (var word in words.Reverse()) _files.Words.Add(word.Text, Sounds(word));
    });

    public Task<string?> SaveCopyAsync(string path) => Task.Run(() =>
    {
        try
        {
            WordFiles.Write(path, [.. _files.Words.Terms.Reverse()]);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return UserFile.Why(e);
        }
    });

    public bool IsPretend => false;

    /// <summary>Done when everything asked so far is in the files.</summary>
    public async Task SavedAsync()
    {
        Task work;
        lock (_gate) work = _work;
        await work.ConfigureAwait(false);
        await _files.Saved.ConfigureAwait(false);
    }

    /// <summary>Reads the lists again, once for several changes.</summary>
    private void Look()
    {
        lock (_gate)
        {
            if (_looks) return;
            _looks = true;
        }
        Do(() =>
        {
            lock (_gate) _looks = false;
            Volatile.Write(ref _now, Read());
            Changed?.Invoke();
        });
    }

    private YourLists Read()
    {
        var terms = _files.Words.Terms;
        Correction[] once = [.. _files.Corrections.All.Where(c => c.Count < CorrectionPairs.SeenToLearn && !IsLearned(c)).Select(c => new Correction(c.Heard, c.Term, "You corrected this once"))];
        return new YourLists([.. terms.Reverse().Select(AsWord)], once,
            [.. terms.Reverse().Where(t => t.Learned).SelectMany(t => t.SoundsLike.Select(s => new Correction(s, t.Term, "Learned from your corrections")))], once,
            [.. _files.Phrases.Load().Reverse().DistinctBy(p => p.Phrase, StringComparer.OrdinalIgnoreCase).Select(p => new Phrase(p.Phrase, DoesTheSameAs(p.CommandId)))],
            // The apps on this PC are only looked for when there is a name to check: that takes a moment.
            [.. _files.Apps.All.Select(n => new AppName(n.App, n.Say, IsInstalled: AppNameRules.IsInstalled(n.App, Apps)))],
            _files.Words.Problem is not null ? $"Your words could not be read, so this list starts empty. When you add one, the old file is kept as {UserVocabulary.FileName}.bad."
                : _files.Apps.CouldNotBeRead ? $"Your short names for apps could not be read, so that list starts empty. When you add one, the old file is kept as {AppShortNames.FileName}.bad." : null);

        bool IsLearned(CorrectionPairs.Seen c) => terms.Any(t => t.Term.Equals(c.Term, StringComparison.OrdinalIgnoreCase) && t.SoundsLike.Contains(c.Heard, StringComparer.OrdinalIgnoreCase));
    }

    // The command's own words say best what it does, and they are always right.
    private string DoesTheSameAs(string commandId) => _data.Value.Commands.Commands.FirstOrDefault(c => c.Id == commandId) is { Patterns: [var pattern, ..] }
        ? $"Does the same as “{pattern.Text}”" : "Does nothing now, because that command is gone";

    private static Word AsWord(UserTerm term) => new(term.Term, string.Join(", ", term.SoundsLike), term.Learned);

    private static string[] Sounds(Word word) => word.Sounds.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Like <see cref="Do"/>, with an answer: why it was not done.</summary>
    private Task<string?> DoAsync(Func<string?> work)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Do(() =>
        {
            var why = "It didn’t work. Try again.";
            try
            {
                why = work();
            }
            finally
            {
                done.SetResult(why);
            }
        });
        return done.Task;
    }

    private void Do(Action work)
    {
        lock (_gate)
        {
            _work = _work.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception e)
                {
                    _note($"  ! the user's words: {e.GetType().Name}: {e.Message}");
                }
            }, TaskScheduler.Default);
        }
    }
}
