using System.Text;
using Assistant.Understand.Files;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>
/// A list of words in a file the user chose (24 Dec 2026): text or CSV with one word on each line, or a .hexwords file. A line
/// can also say what the word sounds like: "Raunak = rownak, ronak", or in further columns of a CSV file.
/// </summary>
public static class WordFiles
{
    /// <summary>The first line of our own CSV file.</summary>
    private const string Word = "Word", Sounds = "Sounds like";

    /// <summary>The words in it, as they are there: <see cref="WordRules"/> says which of them can be used.</summary>
    /// <exception cref="InvalidDataException">It is no such file; the message is for the user.</exception>
    /// <exception cref="IOException">It can't be read. The same goes for UnauthorizedAccessException.</exception>
    public static (IReadOnlyList<UserTerm> Terms, IReadOnlyList<LeftOut> Out) Read(string path)
    {
        if (new FileInfo(path).Length > HexWords.MaxBytes) throw new InvalidDataException("This file is larger than 8 MB, so it is not a list of words.");
        var bytes = File.ReadAllBytes(path);
        if (bytes is [(byte)'P', (byte)'K', ..] or [0xD0, 0xCF, ..]) throw new InvalidDataException("This is an Excel file. In Excel, save it as a CSV file, and bring that in.");
        if (Path.GetExtension(path).Equals(".hexwords", StringComparison.OrdinalIgnoreCase))
        {
            var read = HexWords.Read(bytes);
            return (read.Terms, [.. read.Skipped.Select(why => new LeftOut(why.Split(": ", 2)[0], why.Split(": ", 2)[^1]))]);
        }
        var text = Decode(bytes);
        if (text.Contains('\0')) throw new InvalidDataException("There is no text in this file.");
        var lines = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase) ? Csv.Read(text) : [.. text.Split('\n').Select(l => (IReadOnlyList<string>)[l])];
        var terms = new List<UserTerm>();
        foreach (var fields in lines)
        {
            var first = fields[0].Trim();
            if (first.Length == 0 && fields.All(string.IsNullOrWhiteSpace)) continue;
            if (terms.Count == 0 && first == Word && fields.Count > 1 && fields[1].Trim() == Sounds) continue;
            // At the very start it is a part of the word.
            string[] parts = first.IndexOf('=') > 0 ? first.Split('=', 2) : [first];
            terms.Add(new UserTerm(parts[0].Trim(), [.. parts.Skip(1).Concat(fields.Skip(1)).SelectMany(s => s.Split(',')).Select(s => s.Trim()).Where(s => s.Length > 0)]));
        }
        return (terms, []);
    }

    /// <summary>All words, in the format that the file's name says: .hexwords or else CSV.</summary>
    public static void Write(string path, IReadOnlyList<UserTerm> terms)
    {
        var text = Path.GetExtension(path).Equals(".hexwords", StringComparison.OrdinalIgnoreCase) ? HexWords.Write(terms)
            : Csv.Write([[Word, Sounds], .. terms.Select(t => (IReadOnlyList<string>)[t.Term, string.Join(", ", t.SoundsLike)])]);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: !path.EndsWith(".hexwords", StringComparison.OrdinalIgnoreCase)));
    }

    // Excel's "CSV" is in the PC's old character set, its "CSV UTF-8" is not.
    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
        try
        {
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            // 0 is the old character set of this PC.
            return (CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Latin1).GetString(bytes);
        }
    }
}
