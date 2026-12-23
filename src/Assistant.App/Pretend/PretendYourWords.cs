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
    ]);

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

    private Task<string?> Set(IReadOnlyList<Word> words)
    {
        Now = Now with { Words = words };
        Changed?.Invoke();
        return Task.FromResult<string?>(null);
    }

    private static bool Same(Word word, string text) => word.Text.Equals(text, StringComparison.OrdinalIgnoreCase);
}
