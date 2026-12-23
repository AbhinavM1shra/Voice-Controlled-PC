using Assistant.Understand.Files;

namespace Assistant.Understand.Routing;

/// <summary>
/// Wordings the user said yes to (15 Dec 2026): a near miss Block 9 asked about ("start a new
/// numbered list -- do that, or type it?") runs directly the next time. One line per phrase,
/// "canonical phrase&lt;TAB&gt;command id", in a file on this PC only (never in git): by default
/// %LOCALAPPDATA%\VoiceAccess\personal_phrases.tsv. A file that cannot be read or written is
/// skipped; learning then lasts until the app closes. Thread-safe, and no change waits for the disk.
/// </summary>
public sealed class PersonalPhrases
{
    private readonly Lock _lock = new();
    private readonly UserFile? _file;
    /// <summary>The file's own lines: also those that are not a phrase stay in it.</summary>
    private readonly List<string> _lines = [];
    private int _version;

    /// <param name="path">The file; null keeps phrases in memory only (tests).</param>
    public PersonalPhrases(string? path)
    {
        if (path is null) return;
        _file = new UserFile(path);
        try
        {
            if (_file.Read() is { } text) _lines.AddRange(text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _file.SetAside();
        }
    }

    public const string FileName = "personal_phrases.tsv";

    /// <summary>The saved phrases, oldest first; none when there is no file.</summary>
    public IReadOnlyList<(string Phrase, string CommandId)> Load()
    {
        lock (_lock) return [.. _lines.Select(Parse).OfType<(string, string)>()];
    }

    /// <summary>Goes up at every change, so that a running pipeline knows when to look again.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>Something in it changed. Raised on the thread that changed it.</summary>
    public event Action? Changed;

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Saved => _file?.Written ?? Task.CompletedTask;

    /// <summary>Adds one phrase to the file.</summary>
    public void Save(string phrase, string commandId)
    {
        lock (_lock)
        {
            _lines.Add($"{phrase}\t{commandId}");
            Write();
        }
        Changed?.Invoke();
    }

    /// <summary>Forgets a phrase. False: it is not there.</summary>
    public bool Remove(string phrase)
    {
        lock (_lock)
        {
            if (_lines.RemoveAll(l => Parse(l)?.Phrase.Equals(phrase, StringComparison.OrdinalIgnoreCase) == true) == 0) return false;
            Write();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Forgets all of them, and takes the file away.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _lines.Clear();
            Interlocked.Increment(ref _version);
            _file?.Write(null);
        }
        Changed?.Invoke();
    }

    private void Write()
    {
        Interlocked.Increment(ref _version);
        _file?.Write(string.Concat(_lines.Select(l => l + Environment.NewLine)));
    }

    private static (string Phrase, string CommandId)? Parse(string line) =>
        line.Split('\t') is [var phrase, var id] && phrase.Trim() is { Length: > 0 } p && id.Trim() is { Length: > 0 } i ? (p, i) : null;
}
