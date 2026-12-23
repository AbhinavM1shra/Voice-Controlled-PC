using Assistant.App.Engine;

namespace Assistant.App.Pretend;

/// <summary>Made-up lists that can be changed and are never saved: for --pretend, the pictures and the tests.</summary>
internal sealed class PretendYourWords : IYourWords
{
    public YourLists Now { get; private set; } = new(
    [
        new("Priya", Kind: "Name"),
        new("Bengaluru", "beng a loo roo", Kind: "Place"),
        new("Karthik", Kind: "Name", Note: "Heard wrong twice this week"),
        new("ThinkPad", Kind: "Work word", Note: "Always written with a capital P"),
    ],
    [new("Dipika", "Deepika", "You corrected this twice", "Name")],
    [new("Ramon", "Rahul", "You fixed this 3 times"), new("Preyavi", "Priya", "You fixed this 3 times")],
    [new("Buddha", "B402", "You fixed this once")],
    [new("Start a new numbered list", "Starts a numbered list"), new("Make it louder", "Turns the volume up")],
    [new("Outlook", "mail", "#005eb0"), new("Word", "Word", "#394edb"), new("Teams", "Teams", "#6d35e0"), new("Chrome", "browser", "#0b6a5b")]);

    public event Action? Changed;

    public Task<string?> AddAsync(Word word)
    {
        // At the top, where it is seen. A word that is already there comes back up and is not there twice.
        var same = Now.Words.FirstOrDefault(w => Same(w, word.Text));
        var added = same is null ? word : word.Sounds.Length > 0 ? same with { Sounds = word.Sounds } : same;
        return Set([added, .. Now.Words.Where(w => w != same)]);
    }

    public Task<string?> ChangeAsync(string text, Word word) => Set([.. Now.Words.Select(w => Same(w, text) ? word : w)]);

    public void Remove(Word word) => Set([.. Now.Words.Where(w => w != word)]);

    public void Learn(Correction correction)
    {
        Now = Now with { Corrections = [.. Now.Corrections.Where(c => c != correction)] };
        AddAsync(new Word(correction.Right, Kind: correction.Kind));
    }

    public void Forget(Correction correction)
    {
        Now = Now with { Corrections = [.. Now.Corrections.Where(c => c != correction)], Learning = [.. Now.Learning.Where(c => c != correction)] };
        Changed?.Invoke();
    }

    public void Undo(Correction fix)
    {
        Now = Now with { Fixes = [.. Now.Fixes.Where(f => f != fix)] };
        Changed?.Invoke();
    }

    public void Remove(Phrase phrase)
    {
        Now = Now with { Phrases = [.. Now.Phrases.Where(p => p != phrase)] };
        Changed?.Invoke();
    }

    public Task<IReadOnlyList<string>> InstalledAppsAsync() => Task.FromResult<IReadOnlyList<string>>([.. Now.Apps.Select(a => a.Name)]);

    public Task<string?> SetAsync(AppName? old, AppName now) => Task.FromResult<string?>(null);

    public void Remove(AppName app)
    {
        Now = Now with { Apps = [.. Now.Apps.Where(a => a != app)] };
        Changed?.Invoke();
    }

    public Task<WordList> ReadAsync(string path) => Task.FromResult(new WordList([], []));

    public void Add(IReadOnlyList<Word> words)
    {
    }

    public Task<string?> SaveCopyAsync(string path) => Task.FromResult<string?>(null);

    public bool IsPretend => true;

    private Task<string?> Set(IReadOnlyList<Word> words)
    {
        Now = Now with { Words = words };
        Changed?.Invoke();
        return Task.FromResult<string?>(null);
    }

    private static bool Same(Word word, string text) => word.Text.Equals(text, StringComparison.OrdinalIgnoreCase);
}
