namespace Assistant.Act.Platform;

/// <summary>One word read off the screen by OCR. Rect is [x, y, width, height] in physical screen pixels.</summary>
/// <param name="Confidence">0-1 when the engine gives one (Windows AI TextRecognizer); null for Windows.Media.Ocr.</param>
public sealed record TextWord(string Text, IReadOnlyList<int> Rect, double? Confidence);

/// <summary>One line of words as the OCR engine grouped them.</summary>
public sealed record TextLine(string Text, IReadOnlyList<int> Rect, IReadOnlyList<TextWord> Words);

/// <summary>
/// What OCR read in one window (screen perception plan, Week 1, 16 Dec 2026). The image is kept in
/// memory only, like audio: neither it nor the words are ever written to disk.
/// </summary>
public sealed record ScreenTextRead
{
    /// <summary>"windows.media.ocr" or "windows.ai.text_recognizer".</summary>
    public required string Engine { get; init; }

    /// <summary>The screen area read, [x, y, width, height] in physical pixels (the window's visible frame).</summary>
    public required IReadOnlyList<int> Area { get; init; }

    /// <summary>How much the image was enlarged before OCR (1 = as captured).</summary>
    public double ImageScale { get; init; } = 1;

    public required IReadOnlyList<TextLine> Lines { get; init; }

    public long CaptureMs { get; init; }

    public long OcrMs { get; init; }

    /// <summary>The window that was read (Week 2: fusion checks it is still the snapshot's window).</summary>
    public nint Window { get; init; }

    public int WordCount => Lines.Sum(l => l.Words.Count);
}

/// <summary>Control names as people read them (16 Dec 2026, from the Week 1 logs).</summary>
public static class UiText
{
    /// <summary>
    /// Drops icon-font glyphs (Unicode private use, U+E000-U+F8FF: Segoe MDL2 / Fluent icons, as in
    /// Calculator's "\uECCE Programmer") and zero-width characters, and folds runs of white space.
    /// A glyph-only name becomes "" (an unnamed node).
    /// </summary>
    public static string Clean(string name)
    {
        if (name.Length == 0) return name;
        var sb = new System.Text.StringBuilder(name.Length);
        var space = false;
        foreach (var ch in name)
        {
            if (ch is >= '\uE000' and <= '\uF8FF' or >= '\u200B' and <= '\u200F' or '\uFEFF') continue;
            if (char.IsWhiteSpace(ch))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(ch);
        }
        return sb.ToString();
    }
}

/// <summary>Reads the text in a window with OCR. Implementations live in Assistant.Perception (Windows SDK).</summary>
public interface IScreenTextReader
{
    /// <summary>The engine used, as in <see cref="ScreenTextRead.Engine"/>.</summary>
    string Engine { get; }

    /// <summary>
    /// Captures the visible part of <paramref name="window"/> and reads its text. Throws
    /// InvalidOperationException when the window cannot be captured (minimised, gone).
    /// </summary>
    Task<ScreenTextRead> ReadAsync(nint window, double imageScale, CancellationToken cancel);
}
