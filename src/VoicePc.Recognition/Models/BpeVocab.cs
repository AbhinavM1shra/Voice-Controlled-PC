using System.Globalization;
using System.Text;

namespace VoicePc.Recognition.Models;

/// <summary>
/// Builds the <c>bpe.vocab</c> sherpa-onnx needs to turn hotword text into tokens for NeMo models.
/// </summary>
/// <remarks>
/// sherpa-onnx's own exporter writes it from the SentencePiece model as "piece TAB score"
/// (scripts/nemo/generate_bpe_vocab.py), but the published Parakeet TDT v2 package predates that
/// and ships only tokens.txt. In a SentencePiece BPE model the score of each piece is minus its merge
/// rank, and pieces are numbered in that order (merges first, single characters last, as tokens.txt
/// shows), so "−id" reproduces the merge priorities that hotword encoding needs. Checked here:
/// with the rebuilt file, hotwords turned Parakeet's "Switch to ed." into "Switch to Edge." and
/// "close word" into "Close Word.".
/// </remarks>
public static class BpeVocab
{
    public const string FileName = "bpe.vocab";

    /// <summary>Returns the path of bpe.vocab next to <paramref name="tokensPath"/>, writing it from tokens.txt if needed.</summary>
    public static string EnsureFor(string tokensPath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(tokensPath))!;
        string target = Path.Combine(dir, FileName);
        if (File.Exists(target) && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(tokensPath))
        {
            return target;
        }
        string text = FromTokens(File.ReadAllLines(tokensPath, Encoding.UTF8));
        try
        {
            File.WriteAllText(target, text, new UTF8Encoding(false));
            return target;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Read-only models folder: write it next to the app's temp files instead.
            string fallback = Path.Combine(Path.GetTempPath(), "voicepc-" + Path.GetFileName(dir) + "-" + FileName);
            File.WriteAllText(fallback, text, new UTF8Encoding(false));
            return fallback;
        }
    }

    /// <summary>Converts tokens.txt lines ("piece id") to bpe.vocab lines ("piece TAB score"), skipping the blank symbol.</summary>
    public static string FromTokens(IEnumerable<string> tokenLines)
    {
        var sb = new StringBuilder();
        foreach (string line in tokenLines)
        {
            int space = line.LastIndexOf(' ');
            if (space <= 0 || !int.TryParse(line.AsSpan(space + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
            {
                continue;
            }
            string piece = line[..space];
            if (piece is "<blk>" or "<blank>")
            {
                continue;
            }
            float score = piece.StartsWith('<') && piece.EndsWith('>') ? 0f : -id;
            sb.Append(piece).Append('\t').Append(score.ToString("0.0", CultureInfo.InvariantCulture)).Append('\n');
        }
        return sb.ToString();
    }
}
