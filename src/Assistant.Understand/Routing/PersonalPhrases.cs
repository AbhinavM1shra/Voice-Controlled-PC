namespace Assistant.Understand.Routing;

/// <summary>
/// Wordings the user said yes to (15 Dec 2026): a near miss Block 9 asked about ("start a new
/// numbered list -- do that, or type it?") runs directly the next time. One line per phrase,
/// "canonical phrase&lt;TAB&gt;command id", in a file on this PC only (never in git): by default
/// %LOCALAPPDATA%\VoiceAccess\personal_phrases.tsv. A file that cannot be read or written is
/// skipped; learning then lasts until the app closes.
/// </summary>
public sealed class PersonalPhrases
{
    private readonly object _lock = new();

    /// <param name="path">The file; null keeps phrases in memory only (tests).</param>
    public PersonalPhrases(string? path) => Path = path;

    public string? Path { get; }

    /// <summary>The default file: %LOCALAPPDATA%\VoiceAccess\personal_phrases.tsv.</summary>
    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceAccess", "personal_phrases.tsv");

    /// <summary>The saved phrases, oldest first; none when there is no file.</summary>
    public IReadOnlyList<(string Phrase, string CommandId)> Load()
    {
        if (Path is null || !File.Exists(Path)) return [];
        try
        {
            return File.ReadAllLines(Path)
                .Select(l => l.Split('\t'))
                .Where(p => p.Length == 2 && p[0].Trim().Length > 0 && p[1].Trim().Length > 0)
                .Select(p => (p[0].Trim(), p[1].Trim()))
                .ToList();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Adds one phrase to the file. False when it could not be written.</summary>
    public bool Save(string phrase, string commandId)
    {
        if (Path is null) return true;
        try
        {
            lock (_lock)
            {
                if (System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                File.AppendAllLines(Path, [$"{phrase}\t{commandId}"]);
            }
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
