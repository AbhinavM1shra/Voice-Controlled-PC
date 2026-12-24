using System.Text;
using System.Text.Json;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Files;

namespace Assistant.Understand.Dictation;

/// <param name="Term">What the user changed it to.</param>
/// <param name="Heard">What had been typed.</param>
public sealed record Correction(string Term, string Heard);

/// <summary>
/// What a fix teaches (20 Dec 2026; the rules come from Hex, MIT, (c) 2026 Christopher Langton): the
/// field just after a dictation is compared with the field once the user has finished with it. Words
/// inside the dictated text that were replaced by a name-like word or short phrase ("rownak" ->
/// "Raunak") are a pair. Edits elsewhere, rewrites, and ordinary words teach nothing. Pure.
/// </summary>
public static class Corrections
{
    private const int MaxWords = 400, MaxTermWords = 3, MaxHeardWords = 4, MaxPairs = 5, MaxChangedPercent = 60, MinChanged = 3;

    private readonly record struct Token(string Word, int Start, bool SentenceStart);

    public static IReadOnlyList<Correction> Find(string before, string inserted, string after)
    {
        inserted = inserted.Trim();
        if (before == after || inserted.Length == 0) return [];
        var at = LastWhole(before, inserted);
        if (at < 0) return [];
        var old = Tokenize(before);
        var now = Tokenize(after);
        // What is the same at both ends (the rest of a long document) does not need comparing.
        var head = 0;
        while (head < old.Count && head < now.Count && old[head].Word == now[head].Word) head++;
        var tail = 0;
        while (tail < old.Count - head && tail < now.Count - head && old[^(tail + 1)].Word == now[^(tail + 1)].Word) tail++;
        var a = old.GetRange(head, old.Count - head - tail);
        var b = now.GetRange(head, now.Count - head - tail);
        if (a.Count > MaxWords || b.Count > MaxWords) return [];

        bool Inside(Token t) => t.Start >= at && t.Start < at + inserted.Length;
        var words = old.Count(Inside);
        var hunks = Hunks(a, b).Where(h => h.Removed.Count > 0 && h.Removed.All(Inside)).ToList();
        if (hunks.Sum(h => h.Removed.Count) > Math.Max(MinChanged, words * MaxChangedPercent / 100)) return [];

        var pairs = new List<Correction>();
        foreach (var (removed, added) in hunks)
        {
            var heard = removed.Where(t => t.Word.Length > 0).ToList();
            var term = added.Where(t => t.Word.Length > 0).ToList();
            if (term.Count is 0 or > MaxTermWords || heard.Count is 0 or > MaxHeardWords || !term.All(NameLike)) continue;
            var pair = new Correction(string.Join(' ', term.Select(t => t.Word)), string.Join(' ', heard.Select(t => t.Word)));
            if (!UserVocabulary.Same(pair.Term, pair.Heard) && !pairs.Contains(pair) && pairs.Count < MaxPairs) pairs.Add(pair);
        }
        return pairs;
    }

    /// <summary>The last place the text stands on word boundaries, or -1.</summary>
    private static int LastWhole(string text, string part)
    {
        for (var at = text.LastIndexOf(part, StringComparison.Ordinal); at >= 0; at = at == 0 ? -1 : text[..(at + part.Length - 1)].LastIndexOf(part, StringComparison.Ordinal))
        {
            var end = at + part.Length;
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1]) || !char.IsLetterOrDigit(part[0]))
                && (end == text.Length || !char.IsLetterOrDigit(text[end]) || !char.IsLetterOrDigit(part[^1]))) return at;
        }
        return -1;
    }

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var starts = true;
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                if (text[i] is '\n' or '\r' or '\u2028' or '\u2029') starts = true;
                i++;
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            var raw = text[start..i];
            var first = 0;
            while (first < raw.Length && !char.IsLetterOrDigit(raw[first])) first++;
            var last = raw.Length - 1;
            while (last >= first && !char.IsLetterOrDigit(raw[last])) last--;
            tokens.Add(new Token(raw[first..(last + 1)], start, starts));
            var ending = raw.TrimEnd('"', '\'', '”', '’', ')', ']');
            starts = ending.Length > 0 && ending[^1] is ':' or '.' or '!' or '?';
        }
        return tokens;
    }

    private static List<(List<Token> Removed, List<Token> Added)> Hunks(List<Token> a, List<Token> b)
    {
        var same = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
        {
            for (var j = b.Count - 1; j >= 0; j--)
                same[i, j] = a[i].Word == b[j].Word ? same[i + 1, j + 1] + 1 : Math.Max(same[i + 1, j], same[i, j + 1]);
        }
        var hunks = new List<(List<Token>, List<Token>)>();
        var removed = new List<Token>();
        var added = new List<Token>();
        void Close()
        {
            if (removed.Count + added.Count > 0) hunks.Add((removed, added));
            (removed, added) = ([], []);
        }
        for (int i = 0, j = 0; i < a.Count || j < b.Count;)
        {
            if (i < a.Count && j < b.Count && a[i].Word == b[j].Word)
            {
                Close();
                i++;
                j++;
            }
            else if (i < a.Count && (j == b.Count || same[i + 1, j] >= same[i, j + 1])) removed.Add(a[i++]);
            else added.Add(b[j++]);
        }
        Close();
        return hunks;
    }

    /// <summary>All capitals, a capital after the first letter, letters with digits, or a capital away from a sentence's start.</summary>
    private static bool NameLike(Token token)
    {
        var word = token.Word;
        var letters = word.Where(char.IsLetter).ToList();
        if (letters.Count < 2 || word.Split('\'', '’')[0].Equals("I", StringComparison.OrdinalIgnoreCase)) return false;
        return letters.All(char.IsUpper) || word.Skip(1).Any(char.IsUpper) || word.Any(char.IsAsciiDigit) || (!token.SentenceStart && char.IsUpper(word[0]));
    }
}

/// <summary>
/// The fixes seen so far, so that only one made twice is learnt: short pairs of words, never a
/// sentence, at most 512, in %LOCALAPPDATA%\VoiceAccess\correction-pairs.json.
/// </summary>
public sealed class CorrectionPairs
{
    public const int MaxPairs = 512, SeenToLearn = 2;

    /// <summary>One entry of the file.</summary>
    public sealed record Seen(string Term, string Heard, int Count, long Order);

    /// <summary>Everyday words that must never turn into something else on their own.</summary>
    private static readonly HashSet<string> Everyday = new((
        "a about above across actually after again against all almost along already also always am among an and another any are around " +
        "as ask at away back be because been before behind being below between both bring build but by call can change check clear close " +
        "code come could course day did do does doing done down during each early either enough even every few find first for found from " +
        "get git give go going good great group had has have he hello help her here him his home house how however human i if in into is " +
        "it its just keep know large last later learn leave left let light like line list little local long look made make man many may " +
        "me might money month more morning most much must my name need never new next night no nor not nothing now number of off often " +
        "old on once one only onto open or order other our out over own page paper part people place play point put read right run said " +
        "same say see send set she should show side small so some something soon still stop such take tell ten test text than thank " +
        "thanks that the their them then there these they thing things think third this those though three through time to today " +
        "together tomorrow too two type under until up upon us use using very want was water way we week well went were what when where " +
        "which while who whole whom why will with without woman women word work world would write wrong year years yes yesterday yet you " +
        "young your").Split(' '), StringComparer.OrdinalIgnoreCase);

    private readonly Lock _lock = new();
    private readonly UserFile? _file;
    private readonly List<Seen> _seen = [];

    public CorrectionPairs(string? path = null)
    {
        if (path is null) return;
        _file = new UserFile(path);
        try
        {
            if (_file.Read() is { } text) _seen.AddRange((JsonSerializer.Deserialize<List<Seen>>(text) ?? []).Where(s => s is { Term: not null, Heard: not null }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _file.SetAside(); // starts again
        }
    }

    public const string FileName = "correction-pairs.json";

    /// <summary>Every fix seen so far, the last one first.</summary>
    public IReadOnlyList<Seen> All
    {
        get { lock (_lock) return [.. _seen.OrderByDescending(s => s.Order)]; }
    }

    /// <summary>Something in it changed. Raised on the thread that changed it.</summary>
    public event Action? Changed;

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Saved => _file?.Written ?? Task.CompletedTask;

    /// <summary>Notes one dictation's fixes; returns those now seen often enough to learn.</summary>
    public IReadOnlyList<Correction> Record(IReadOnlyList<Correction> found)
    {
        var learn = new List<Correction>();
        lock (_lock)
        {
            var changed = false;
            foreach (var pair in found.Where(Safe))
            {
                var at = _seen.FindIndex(s => UserVocabulary.Same(s.Term, pair.Term) && UserVocabulary.Same(s.Heard, pair.Heard));
                var order = _seen.Count == 0 ? 1 : _seen.Max(s => s.Order) + 1;
                var now = new Seen(pair.Term, pair.Heard, at < 0 ? 1 : _seen[at].Count + 1, order);
                if (at < 0) _seen.Add(now);
                else _seen[at] = now;
                changed = true;
                if (now.Count >= SeenToLearn) learn.Add(pair);
            }
            if (!changed) return [];
            if (_seen.Count > MaxPairs)
            {
                var keep = _seen.OrderByDescending(s => s.Count).ThenByDescending(s => s.Order).Take(MaxPairs).ToList();
                _seen.Clear();
                _seen.AddRange(keep);
            }
            Save();
        }
        Changed?.Invoke();
        return learn;
    }

    /// <summary>The last time that this fix was made does not count. True: until now it had been made often enough to be learnt, and now it hasn't.</summary>
    public bool TakeBack(Correction pair)
    {
        int left;
        lock (_lock)
        {
            var at = _seen.FindIndex(s => UserVocabulary.Same(s.Term, pair.Term) && UserVocabulary.Same(s.Heard, pair.Heard));
            if (at < 0) return false;
            left = _seen[at].Count - 1;
            if (left <= 0) _seen.RemoveAt(at);
            else _seen[at] = _seen[at] with { Count = left };
            Save();
        }
        Changed?.Invoke();
        return left == SeenToLearn - 1;
    }

    /// <summary>All of these are everyday words, so they must stay what they are.</summary>
    public static bool IsEveryday(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words && words.All(Everyday.Contains);

    /// <summary>Forgets a fix, as if it had never been made.</summary>
    public bool Forget(string term, string heard)
    {
        lock (_lock)
        {
            if (_seen.RemoveAll(s => UserVocabulary.Same(s.Term, term) && UserVocabulary.Same(s.Heard, heard)) == 0) return false;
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
            _seen.Clear();
            _file?.Write(null);
        }
        Changed?.Invoke();
    }

    /// <summary>Short, not everyday words, and close enough in sound or spelling to be a mishearing.</summary>
    public static bool Safe(Correction pair)
    {
        if (pair.Term.Length > UserVocabulary.MaxTermChars || pair.Heard.Length > UserVocabulary.MaxTermChars
            || (pair.Term + pair.Heard).IndexOfAny(['@', '/', '\\', ':']) >= 0) return false;
        if (IsEveryday(pair.Heard)) return false;
        var term = Letters(pair.Term);
        var heard = Letters(pair.Heard);
        if (term.Length < 2 || heard.Length < 3 || heard.Length * 2 < term.Length || heard.Length > (term.Length * 3) + 2) return false;
        var (ts, hs) = (Skeleton(term), Skeleton(heard));
        return (ts.Length > 0 && hs.Length > 0 && Distance(ts, hs) <= Math.Max(1, Math.Max(ts.Length, hs.Length) / 2))
            || Distance(term, heard) <= Math.Max(1, Math.Max(term.Length, heard.Length) / 3);
    }

    private static string Letters(string text) => new([.. text.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    /// <summary>The consonants, roughly by sound: "rownak" and "Raunak" are both "rnk".</summary>
    private static string Skeleton(string letters)
    {
        var sb = new StringBuilder();
        void Push(char c)
        {
            if (sb.Length == 0 || sb[^1] != c) sb.Append(c);
        }
        for (var i = 0; i < letters.Length; i++)
        {
            var c = letters[i];
            switch (c)
            {
                case 'a' or 'e' or 'i' or 'o' or 'u' or 'y': if (i == 0) Push('*'); break;
                case 'w': break;
                case 'h': if (i == 0) Push('h'); break;
                case 'b' or 'v': Push('p'); break;
                case 'd': Push('t'); break;
                case 'g' or 'c' or 'q': Push('k'); break;
                case 'z': Push('s'); break;
                case 'x': Push('k'); Push('s'); break;
                case 'p' when i + 1 < letters.Length && letters[i + 1] == 'h': Push('f'); i++; break;
                default: Push(c); break;
            }
        }
        return sb.ToString();
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var up = row[j];
                row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1));
                corner = up;
            }
        }
        return row[b.Length];
    }

    private void Save() => _file?.Write(JsonSerializer.Serialize(_seen));
}
