using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Understand.Files;

namespace Assistant.Understand.Dictation.Formatting;

/// <param name="Term">How it is written.</param>
/// <param name="SoundsLike">What the recogniser may write instead.</param>
/// <param name="Learned">Learnt from the user's corrections, not imported.</param>
public sealed record UserTerm(string Term, IReadOnlyList<string> SoundsLike, bool Learned = false);

/// <summary>
/// The user's own words (20 Dec 2026), beside formatting.yaml's vocabulary: learnt from corrections
/// or imported from a .hexwords file, kept in %LOCALAPPDATA%\VoiceAccess\vocabulary.json (never in
/// git). The formatter and the recogniser's hotwords follow a change at once. Thread-safe, and no
/// change waits for the disk.
/// </summary>
public sealed class UserVocabulary
{
    public const int MaxTerms = 500, MaxTermChars = 64, MaxSpellings = 16, MaxSpellingWords = 8;

    /// <summary>
    /// How many of the terms go to the recogniser as hints: the last ones added. The others still work as fixes. Measured on
    /// 24 Dec 2026 with 124 recorded clips (815 words) and names that nobody says in them. With 50 names 4 words were heard
    /// otherwise and none as one of the names; with 100 names 5 and 1, with 200 names 8 and 3, with 400 names 12 and 3.
    /// </summary>
    public const int MaxHints = 50;

    private readonly Lock _lock = new();
    private readonly UserFile? _file;
    private readonly List<UserTerm> _terms = [];
    private int _version;

    /// <param name="path">Null: memory only.</param>
    public UserVocabulary(string? path = null)
    {
        if (path is null) return;
        _file = new UserFile(path);
        try
        {
            if (_file.Read() is not { } text) return;
            var saved = JsonSerializer.Deserialize<List<UserTerm>>(text) ?? [];
            _terms.AddRange(saved.Where(t => t is { Term: not null, SoundsLike: not null }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _file.SetAside();
            Problem = $"{path} could not be read ({e.Message}); a change will replace it, with the old file kept as .bad";
        }
    }

    public const string FileName = "vocabulary.json";

    /// <summary>Why the file could not be read; null again after a change, which writes a new one.</summary>
    public string? Problem { get; private set; }

    /// <summary>Something in it changed. Raised on the thread that changed it.</summary>
    public event Action? Changed;

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Saved => _file?.Written ?? Task.CompletedTask;

    /// <summary>Goes up at every change, so that readers rebuild their index.</summary>
    public int Version => Volatile.Read(ref _version);

    public IReadOnlyList<UserTerm> Terms
    {
        get { lock (_lock) return [.. _terms]; }
    }

    /// <summary>What to send to the recogniser: the last terms added, the very last one first.</summary>
    public IReadOnlyList<string> Hints
    {
        get { lock (_lock) return [.. Enumerable.Reverse(_terms).Take(MaxHints).Select(t => t.Term)]; }
    }

    /// <summary>Adds a term, or the spellings it does not have yet to a term that is there. False: nothing new, or the list is full.</summary>
    public bool Add(string term, IReadOnlyList<string> soundsLike, bool learned = false)
    {
        lock (_lock)
        {
            var at = _terms.FindIndex(t => Same(t.Term, term));
            if (at < 0)
            {
                if (_terms.Count >= MaxTerms) return false;
                _terms.Add(new UserTerm(term, [.. soundsLike.Where(s => !Same(s, term)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxSpellings)], learned));
            }
            else
            {
                var old = _terms[at];
                var more = soundsLike.Where(s => !Same(s, term) && !old.SoundsLike.Any(o => Same(o, s))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (more.Count == 0 || old.SoundsLike.Count >= MaxSpellings) return false;
                _terms[at] = old with { SoundsLike = [.. old.SoundsLike.Concat(more).Take(MaxSpellings)] };
            }
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Writes a term in another way, with these spellings in place of the old ones, in one step. It keeps its place, and whether
    /// it was learnt. False: it is not there, or the new way to write it is another term already.
    /// </summary>
    public bool Edit(string term, string newTerm, IReadOnlyList<string> soundsLike)
    {
        lock (_lock)
        {
            var at = _terms.FindIndex(t => Same(t.Term, term));
            if (at < 0 || _terms.FindIndex(t => Same(t.Term, newTerm)) is var other && other >= 0 && other != at) return false;
            _terms[at] = _terms[at] with { Term = newTerm, SoundsLike = [.. soundsLike.Where(s => !Same(s, newTerm)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxSpellings)] };
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Forgets one of the things a term is heard as, and the term too when it was learnt and nothing is left of it.</summary>
    public bool RemoveSpelling(string term, string spelling)
    {
        lock (_lock)
        {
            var at = _terms.FindIndex(t => Same(t.Term, term));
            if (at < 0 || !_terms[at].SoundsLike.Any(s => Same(s, spelling))) return false;
            var rest = _terms[at] with { SoundsLike = [.. _terms[at].SoundsLike.Where(s => !Same(s, spelling))] };
            if (rest is { Learned: true, SoundsLike.Count: 0 }) _terms.RemoveAt(at);
            else _terms[at] = rest;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    public bool Remove(string term)
    {
        lock (_lock)
        {
            if (_terms.RemoveAll(t => Same(t.Term, term)) == 0) return false;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Forgets all of them, and takes the file away.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _terms.Clear();
            Interlocked.Increment(ref _version);
            Problem = null;
            _file?.Write(null);
        }
        Changed?.Invoke();
    }

    internal static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true };

    // Under the lock, so that the changes get to the file in their order.
    private void Save()
    {
        Interlocked.Increment(ref _version);
        Problem = null;
        _file?.Write(JsonSerializer.Serialize(_terms, Readable));
    }
}

/// <param name="Terms">What the file adds.</param>
/// <param name="Skipped">What was left out, and why.</param>
public sealed record HexWordsResult(IReadOnlyList<UserTerm> Terms, IReadOnlyList<string> Skipped);

/// <summary>
/// Hex's word file (.hexwords, version 1; Hex's docs/specs/hex-words.md), so that a list can move
/// between the two. Its vocabulary is read as terms, its replacements ("jet hub" -> "GitHub") as a
/// term with that spelling; a replacement that deletes words has no counterpart here and is skipped.
/// </summary>
public static class HexWords
{
    public const int MaxBytes = 8 * 1024 * 1024;

    /// <exception cref="InvalidDataException">Not a .hexwords file.</exception>
    public static HexWordsResult Read(byte[] bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("The file is larger than 8 MB.");
        JsonObject root;
        try
        {
            var text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF');
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false }) as JsonObject
                ?? throw new InvalidDataException("Not a Hex words file.");
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Not a Hex words file: it is not valid JSON.");
        }
        if (Text(root["format"]) != "hex.words") throw new InvalidDataException("Not a Hex words file (format is not hex.words).");
        if (root["version"] is not JsonValue v || !v.TryGetValue<int>(out var version) || version < 1) throw new InvalidDataException("Not a Hex words file (no version).");

        var terms = new List<UserTerm>();
        var skipped = new List<string>();
        var n = 0;
        foreach (var item in root["vocabulary"] as JsonArray ?? [])
        {
            var where = $"vocabulary {++n}";
            if (n > UserVocabulary.MaxTerms)
            {
                skipped.Add($"{where} and after: more than {UserVocabulary.MaxTerms} terms");
                break;
            }
            if (item is not JsonObject o || Clean(Text(o["term"]), int.MaxValue) is not { } term)
            {
                skipped.Add($"{where}: no usable term");
                continue;
            }
            var spellings = new List<string>();
            foreach (var s in o["soundsLike"] as JsonArray ?? [])
            {
                if (spellings.Count < UserVocabulary.MaxSpellings && Clean(Text(s), UserVocabulary.MaxSpellingWords) is { } spelling) spellings.Add(spelling);
                else skipped.Add($"{where}: a spelling that cannot be used");
            }
            terms.Add(new UserTerm(term, spellings));
        }
        n = 0;
        foreach (var item in root["replacements"] as JsonArray ?? [])
        {
            var where = $"replacement {++n}";
            if (n > 1000)
            {
                skipped.Add($"{where} and after: more than 1000 replacements");
                break;
            }
            if (item is JsonObject o && Clean(Text(o["heard"]), UserVocabulary.MaxSpellingWords) is { } heard && Clean(Text(o["write"]), int.MaxValue) is { } write)
                terms.Add(new UserTerm(write, [heard]));
            else skipped.Add($"{where}: it deletes words, or is too long");
        }
        return new HexWordsResult(terms, skipped);
    }

    public static string Write(IEnumerable<UserTerm> terms)
    {
        var list = new JsonArray();
        foreach (var t in terms.Take(UserVocabulary.MaxTerms))
        {
            var o = new JsonObject { ["term"] = t.Term };
            if (t.SoundsLike.Count > 0) o["soundsLike"] = new JsonArray([.. t.SoundsLike.Take(UserVocabulary.MaxSpellings).Select(s => (JsonNode)s)]);
            list.Add((JsonNode)o);
        }
        return new JsonObject
        {
            ["format"] = "hex.words",
            ["version"] = 1,
            ["madeBy"] = new JsonObject { ["app"] = "Voice Access", ["version"] = "1" },
            ["vocabulary"] = list,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Composed, single spaces; null when empty, without a letter or digit, too long, or with a hidden character.</summary>
    internal static string? Clean(string? text, int maxWords)
    {
        if (text is null) return null;
        var words = text.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var clean = string.Join(' ', words);
        var hidden = clean.Any(c => char.IsControl(c)
            || (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format && c is not ('\u200C' or '\u200D')));
        return words.Length <= maxWords && clean.EnumerateRunes().Count() <= UserVocabulary.MaxTermChars && clean.Any(char.IsLetterOrDigit) && !hidden ? clean : null;
    }
}
