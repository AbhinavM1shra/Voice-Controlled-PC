using System.Text;
using VoicePc.Routing.Text;

namespace VoicePc.Routing;

/// <summary>
/// Reads Spelling mode (architecture doc, Layer 4: "Letters, digits and symbols"). Accepts what Windows
/// Voice Access's spelling window accepts: letters (also as the recogniser tends to write them:
/// "bee", "see", "why"), the NATO phonetic alphabet, digits and symbols, with "cap" before a letter
/// for a capital (letters are lower case by default). As in Voice Access, anything else spells
/// nothing rather than guessing.
/// </summary>
public static class SpellingParser
{
    private static readonly Dictionary<string, char> Letters = Build(
        ("a", 'a'), ("ay", 'a'), ("alpha", 'a'), ("alfa", 'a'),
        ("b", 'b'), ("be", 'b'), ("bee", 'b'), ("bravo", 'b'),
        ("c", 'c'), ("see", 'c'), ("sea", 'c'), ("cee", 'c'), ("charlie", 'c'),
        ("d", 'd'), ("dee", 'd'), ("delta", 'd'),
        ("e", 'e'), ("echo", 'e'),
        ("f", 'f'), ("ef", 'f'), ("eff", 'f'), ("foxtrot", 'f'),
        ("g", 'g'), ("gee", 'g'), ("golf", 'g'),
        ("h", 'h'), ("aitch", 'h'), ("haitch", 'h'), ("hotel", 'h'),
        ("i", 'i'), ("eye", 'i'), ("india", 'i'),
        ("j", 'j'), ("jay", 'j'), ("juliet", 'j'), ("juliett", 'j'),
        ("k", 'k'), ("kay", 'k'), ("kilo", 'k'),
        ("l", 'l'), ("el", 'l'), ("ell", 'l'), ("lima", 'l'),
        ("m", 'm'), ("em", 'm'), ("mike", 'm'),
        ("n", 'n'), ("en", 'n'), ("november", 'n'),
        ("o", 'o'), ("oh", 'o'), ("owe", 'o'), ("oscar", 'o'),
        ("p", 'p'), ("pee", 'p'), ("pea", 'p'), ("papa", 'p'),
        ("q", 'q'), ("queue", 'q'), ("cue", 'q'), ("quebec", 'q'),
        ("r", 'r'), ("are", 'r'), ("ar", 'r'), ("romeo", 'r'),
        ("s", 's'), ("es", 's'), ("ess", 's'), ("sierra", 's'),
        ("t", 't'), ("tee", 't'), ("tea", 't'), ("tango", 't'),
        ("u", 'u'), ("you", 'u'), ("uniform", 'u'),
        ("v", 'v'), ("vee", 'v'), ("victor", 'v'),
        ("w", 'w'), ("whiskey", 'w'), ("whisky", 'w'), ("doubleyou", 'w'),
        ("x", 'x'), ("ex", 'x'), ("xray", 'x'),
        ("y", 'y'), ("why", 'y'), ("wye", 'y'), ("yankee", 'y'),
        ("z", 'z'), ("zed", 'z'), ("zee", 'z'), ("zulu", 'z'));

    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        ["space"] = " ", ["dash"] = "-", ["hyphen"] = "-", ["minus"] = "-", ["underscore"] = "_",
        ["dot"] = ".", ["period"] = ".", ["point"] = ".", ["comma"] = ",", ["at"] = "@",
        ["hash"] = "#", ["hashtag"] = "#", ["pound"] = "#", ["dollar"] = "$", ["percent"] = "%",
        ["ampersand"] = "&", ["asterisk"] = "*", ["star"] = "*", ["plus"] = "+", ["equals"] = "=", ["equal"] = "=",
        ["slash"] = "/", ["backslash"] = "\\", ["colon"] = ":", ["semicolon"] = ";", ["apostrophe"] = "'",
        ["quote"] = "\"", ["tilde"] = "~", ["caret"] = "^", ["pipe"] = "|", ["backtick"] = "`",
    };

    /// <summary>Two-word names, checked before single words ("double you", "full stop", "question mark").</summary>
    private static readonly Dictionary<(string, string), string> Pairs = new()
    {
        [("double", "you")] = "w", [("double", "u")] = "w", [("x", "ray")] = "x", [("ex", "ray")] = "x",
        [("full", "stop")] = ".", [("question", "mark")] = "?", [("exclamation", "mark")] = "!", [("exclamation", "point")] = "!",
        [("at", "sign")] = "@", [("dollar", "sign")] = "$", [("percent", "sign")] = "%", [("and", "sign")] = "&",
        [("forward", "slash")] = "/", [("back", "slash")] = "\\", [("under", "score")] = "_", [("double", "quote")] = "\"",
        [("single", "quote")] = "'", [("open", "paren")] = "(", [("close", "paren")] = ")", [("left", "paren")] = "(",
        [("right", "paren")] = ")", [("open", "bracket")] = "[", [("close", "bracket")] = "]", [("open", "brace")] = "{",
        [("close", "brace")] = "}", [("less", "than")] = "<", [("greater", "than")] = ">",
    };

    private static readonly HashSet<string> CapWords = new(StringComparer.Ordinal) { "cap", "caps", "capital", "uppercase", "upper" };

    /// <summary>
    /// Parses spelled characters. Returns null (spell nothing) when any word is not a letter, digit or
    /// symbol name; <paramref name="unknown"/> then names the first such word.
    /// </summary>
    public static string? Parse(NormalizedPhrase phrase, out string? unknown)
    {
        unknown = null;
        var sb = new StringBuilder();
        bool capital = false;
        var tokens = phrase.Tokens;
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i].Text;
            string original = phrase.OriginalWords[tokens[i].FirstWord];
            if (CapWords.Contains(t))
            {
                if (t == "upper" && i + 1 < tokens.Count && tokens[i + 1].Text == "case")
                {
                    i++;
                }
                capital = true;
                continue;
            }
            string? chars = null;
            if (i + 1 < tokens.Count && Pairs.TryGetValue((t, tokens[i + 1].Text), out var pair))
            {
                chars = pair;
                i++;
            }
            else if (Letters.TryGetValue(t, out char letter))
            {
                chars = letter.ToString();
            }
            else if (t.All(char.IsAsciiDigit))
            {
                chars = t;
            }
            else if (Symbols.TryGetValue(t, out var symbol))
            {
                chars = symbol;
            }
            else if (t.Length is >= 2 and <= 8 && t.All(char.IsAsciiLetter) && IsAllCaps(original))
            {
                // Recognisers often write quickly spelled letters as one capitalised run ("ABC").
                chars = t;
            }
            if (chars is null)
            {
                unknown = original;
                return null;
            }
            sb.Append(capital ? chars.ToUpperInvariant() : chars);
            capital = false;
        }
        return sb.ToString();
    }

    private static bool IsAllCaps(string word)
    {
        int letters = 0;
        foreach (char c in word)
        {
            if (char.IsLetter(c))
            {
                if (!char.IsUpper(c))
                {
                    return false;
                }
                letters++;
            }
        }
        return letters >= 2;
    }

    private static Dictionary<string, char> Build(params (string Name, char Letter)[] items)
    {
        var d = new Dictionary<string, char>(StringComparer.Ordinal);
        foreach (var (name, letter) in items)
        {
            d[name] = letter;
        }
        return d;
    }
}
