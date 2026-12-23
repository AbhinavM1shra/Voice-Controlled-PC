using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>The files with the user's words, corrections and phrases, which the engine uses at the same time. They are read and changed on other threads, one thing after another.</summary>
internal sealed class RealYourWords : IYourWords
{
    private readonly UserFiles _files;
    private readonly Action<string> _note;
    private readonly Lock _gate = new();
    private Task _work = Task.CompletedTask;
    private YourLists _now = YourLists.Empty;
    private bool _looks;

    /// <param name="note">Gets what went wrong.</param>
    public RealYourWords(UserFiles files, Action<string> note)
    {
        (_files, _note) = (files, note);
        files.Changed += Look;
        Look();
    }

    public YourLists Now => Volatile.Read(ref _now);

    public event Action? Changed;

    public Task<string?> AddAsync(Word word) => DoAsync(() =>
    {
        _files.Words.Add(word.Text, Sounds(word));
        return null;
    });

    public Task<string?> ChangeAsync(string text, Word word) => DoAsync(() =>
    {
        _files.Words.Edit(text, word.Text, Sounds(word));
        return null;
    });

    public void Remove(Word word) => Do(() => _files.Words.Remove(word.Text));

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
        var words = _files.Words;
        return new YourLists([.. words.Terms.Reverse().Select(t => new Word(t.Term, string.Join(", ", t.SoundsLike), t.Learned))], words.Problem);
    }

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
