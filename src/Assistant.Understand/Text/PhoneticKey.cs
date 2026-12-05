using System.Text;

namespace Assistant.Understand.Text;

/// <summary>
/// A small Metaphone-style sound key: words that sound alike get the same key, so a
/// misrecognised "sand" still finds "Send" (both SNT) and "safe" finds "Save" (both SF).
/// Vowels after the first letter are dropped, d/t, f/v/ph, c/k/q, s/z/soft c are merged, and
/// doubled letters count once. Digits are kept as they are. Works on normalised words.
/// </summary>
public static class PhoneticKey
{
    public static string Of(string simplified) =>
        string.Join(' ', simplified.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Word));

    public static string Word(string word)
    {
        if (word.Length == 0) return "";
        if (word.Any(char.IsAsciiDigit)) return word;

        var w = word;
        if (w.Length > 1 && w[..2] is "kn" or "gn" or "pn" or "wr" or "ps") w = w[1..];
        else if (w.StartsWith('x')) w = "s" + w[1..];
        else if (w.StartsWith("wh", StringComparison.Ordinal)) w = "w" + w[2..];

        var key = new StringBuilder();
        for (var i = 0; i < w.Length; i++)
        {
            var c = w[i];
            var next = i + 1 < w.Length ? w[i + 1] : '\0';
            var after = i + 2 < w.Length ? w[i + 2] : '\0';
            if (i > 0 && c == w[i - 1] && c != 'c') continue;

            switch (c)
            {
                case 'a' or 'e' or 'i' or 'o' or 'u':
                    if (i == 0) Emit('A');
                    break;
                case 'b':
                    if (!(i == w.Length - 1 && i > 0 && w[i - 1] == 'm')) Emit('B'); // "dumb"
                    break;
                case 'c':
                    if (next == 'h') { Emit('X'); i++; }
                    else if (next is 'e' or 'i' or 'y') Emit('S');
                    else if (!(i > 0 && w[i - 1] == 'c' && next is not ('e' or 'i' or 'y'))) Emit('K');
                    break;
                case 'd':
                    if (next == 'g' && after is 'e' or 'i' or 'y') { Emit('J'); i++; }
                    else Emit('T');
                    break;
                case 'f' or 'v':
                    Emit('F');
                    break;
                case 'g':
                    if (next == 'h') i++; // "light", "tough": silent or rare, drop
                    else if (next is 'e' or 'i' or 'y') Emit('J');
                    else Emit('K');
                    break;
                case 'h':
                    if (IsVowel(next) && (i == 0 || !IsVowel(w[i - 1]))) Emit('H');
                    break;
                case 'j':
                    Emit('J');
                    break;
                case 'k':
                    if (!(i > 0 && w[i - 1] == 'c')) Emit('K');
                    break;
                case 'p':
                    if (next == 'h') { Emit('F'); i++; }
                    else Emit('P');
                    break;
                case 'q':
                    Emit('K');
                    break;
                case 's':
                    if (next == 'h') { Emit('X'); i++; }
                    else if (next == 'i' && after is 'o' or 'a') Emit('X');
                    else Emit('S');
                    break;
                case 't':
                    if (next == 'h') { Emit('0'); i++; }
                    else if (next == 'i' && after is 'o' or 'a') Emit('X');
                    else Emit('T');
                    break;
                case 'w' or 'y':
                    if (IsVowel(next)) Emit(char.ToUpperInvariant(c));
                    break;
                case 'x':
                    Emit('K');
                    Emit('S');
                    break;
                case 'z':
                    Emit('S');
                    break;
                default:
                    if (char.IsLetter(c)) Emit(char.ToUpperInvariant(c));
                    break;
            }
        }
        return key.ToString();

        void Emit(char k)
        {
            if (key.Length == 0 || key[^1] != k) key.Append(k);
        }
    }

    private static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u';
}
