using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Understand.Text;

/// <summary>
/// 29 Dec 2026, long commands said by four voices: words that were misheard again and again, where the words beside them leave no
/// doubt of what was said. "Open notepad in type hello" ("and"), "open amazon and such for shoes" ("search"), "open you to"
/// (YouTube), "open what's up" (WhatsApp), "play some loafy music" (lofi). One such word cost the whole sentence.
/// </summary>
public static class HeardOrders
{
    /// <summary>How sure such a word is once it is put right.</summary>
    private const double NoDoubt = 0.8;

    /// <summary>What is done before an "and".</summary>
    private static readonly HashSet<string> Done = new(StringComparer.Ordinal)
    {
        "open", "launch", "start", "close", "minimize", "minimise", "maximize", "maximise", "save", "copy", "go", "switch", "scroll", "select", "press", "pause", "mute", "refresh", "reload", "click", "undo",
    };

    /// <summary>"Zoom in", "log in", "type in".</summary>
    private static readonly HashSet<string> TakesIn = new(StringComparer.Ordinal) { "zoom", "log", "sign", "type", "put", "fill", "check", "turn", "key", "write", "come", "get", "plug", "scroll", "search", "look", "find", "play", "enter", "is", "was", "be" };

    private static readonly HashSet<string> OpensIt = new(StringComparer.Ordinal) { "open", "launch", "start", "close", "on", "using", "via", "through", "reopen", "minimize", "minimise" };
    private static readonly HashSet<string> Goes = new(StringComparer.Ordinal) { "go", "switch", "navigate", "get", "back", "jump", "head" };
    private static readonly HashSet<string> Tube = new(StringComparer.Ordinal) { "to", "too", "two", "do", "tube", "tub", "chew", "tune" };
    private static readonly HashSet<string> AfterName = new(StringComparer.Ordinal) { "and", "then", "in", "on", "search", "play", "please", "for", "again", "now" };

    /// <summary>What "lofi" comes out as, before a word it is said with.</summary>
    private static readonly HashSet<string> Lofi = new(StringComparer.Ordinal) { "loafy", "lofty", "loofy", "lofy", "lowfi", "lophi", "loafi", "lofee", "lofie", "laugh-fi", "loafey", "lowfy", "loffy", "low-fi" };
    private static readonly HashSet<string> LofiInTwo = new(StringComparer.Ordinal) { "lo fi", "low fi", "lo fine", "low five", "lo five", "love five", "low fly", "lo fly", "low fine", "lo fee", "low fee", "low fire", "lo fire", "lo phi" };
    private static readonly HashSet<string> IsMusic = new(StringComparer.Ordinal)
    {
        "music", "beat", "beats", "hip", "hiphop", "song", "songs", "radio", "playlist", "playlists", "mix", "mixes", "jazz", "tune", "tunes", "track", "tracks", "remix", "remixes", "video", "videos", "study", "chill", "girl", "sound", "sounds",
    };

    public static SpeechResult Right(SpeechResult speech)
    {
        if (speech.Words.Count < 2) return speech;
        var words = speech.Words.ToList();
        var changed = Apart(words);
        for (var i = 0; i < words.Count; i++)
        {
            var (word, next, before) = (Key(words, i), Key(words, i + 1), Key(words, i - 1));
            if (word is "in" or "an" or "end" && i >= 2 && !TakesIn.Contains(before) && IsOrder(words, i + 1) && words.Take(i - 1).Any(w => Done.Contains(TextNorm.Simplify(w.W)))) Put(i, 1, "and");
            else if (word is "in" or "and" or "on" && next is "email" or "e-mail" or "message" && before is "write" or "compose" or "send" or "start" or "draft") Put(i, 1, next == "message" ? "a" : "an");
            else if (word == "such" && next == "for" && (i == 0 || before is "and" or "then" or "also" or "youtube" or "google" or "amazon" or "chrome" || words[i - 1].W[^1] is ',' or '.')) Put(i, 1, "search");
            else if (word == "you" && Tube.Contains(next) && IsPlace(i) && (i + 2 >= words.Count || AfterName.Contains(Key(words, i + 2)))) Put(i, 2, "YouTube");
            else if ((word is "what's" or "whats" && next is "up" or "app" || word == "what" && next is "sup" or "sapp") && (IsPlace(i) || before is "in" or "from")) Put(i, 2, "WhatsApp");
            else if (word == "g" && next == "mail") Put(i, 2, "Gmail");
            else if ((word is "a" or "the" or "out" or "at" && next is "loop" or "loops" || word is "out" or "at" or "up" or "how" && next is "look") && IsPlace(i) && (i + 2 >= words.Count || AfterName.Contains(Key(words, i + 2)))) Put(i, 2, "Outlook");
            else if (word == "light" && next == "light") Put(i, 1, "night");
            else if (Lofi.Contains(word) && IsMusic.Contains(next)) Put(i, 1, "lofi");
            else if (LofiInTwo.Contains($"{word} {next}") && (IsMusic.Contains(Key(words, i + 2)) || next == "fi")) Put(i, 2, "lofi");
        }
        return changed ? speech with { Words = words, Text = string.Join(' ', words.Select(w => w.W)) } : speech;

        // "Open ...", "on ...", "go to ...".
        bool IsPlace(int at) => at > 0 && (OpensIt.Contains(Key(words, at - 1)) || Key(words, at - 1) == "to" && Goes.Contains(Key(words, at - 2)));

        void Put(int at, int count, string word)
        {
            var (first, last) = (words[at], words[at + count - 1]);
            var end = last.W[^1] is ',' or '.' or '?' or '!' ? last.W[^1..] : "";
            words[at] = new WordInfo((at == 0 ? char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..] : word) + end, first.StartMs, last.EndMs, first.Conf is { } sure ? Math.Max(sure, NoDoubt) : null);
            words.RemoveRange(at + 1, count - 1);
            changed = true;
        }
    }

    /// <summary>"Reply saying,'Yes, I will come": the recogniser left out the space.</summary>
    private static bool Apart(List<WordInfo> words)
    {
        var changed = false;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i].W;
            var at = w.IndexOf(",'", StringComparison.Ordinal) is > 0 and var single ? single : w.IndexOf(",\"", StringComparison.Ordinal);
            if (at <= 0 || at + 2 >= w.Length || !char.IsLetter(w[at + 2]) || !char.IsLetter(w[at - 1])) continue;
            var both = words[i];
            var middle = both.StartMs is { } start && both.EndMs is { } end ? (start + end) / 2 : (int?)null;
            words[i] = both with { W = w[..(at + 1)], EndMs = middle ?? both.EndMs };
            words.Insert(i + 1, both with { W = w[(at + 2)..], StartMs = middle ?? both.StartMs });
            changed = true;
        }
        return changed;
    }

    /// <summary>An order starts here that nobody says after "in": "in type hello", "in go to settings".</summary>
    private static bool IsOrder(List<WordInfo> words, int at) => (Key(words, at), Key(words, at + 1)) switch
    {
        ("type" or "write" or "press" or "click" or "scroll" or "close" or "paste" or "copy", not "") => true,
        ("go", "to" or "back") or ("search", "for") or ("turn", "on" or "off") or ("switch", "to") => true,
        ("open" or "play", not ("" or "store" or "mode" or "office" or "source" or "space" or "tabs" or "windows" or "apps" or "files")) => true,
        _ => false,
    };

    private static string Key(List<WordInfo> words, int at) => at < 0 || at >= words.Count ? "" : words[at].W.Trim(',', '.', '?', '!', ';', ':', '"', '“', '”').Replace('’', '\'').ToLowerInvariant();
}
