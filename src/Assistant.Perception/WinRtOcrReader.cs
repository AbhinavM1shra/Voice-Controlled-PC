using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Assistant.Act.Platform;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Assistant.Perception;

/// <summary>
/// OCR with the engine built into Windows 10 and 11 (Windows.Media.Ocr): no download, no NPU, runs
/// unpackaged. Uses the user's display language when an OCR pack is installed for it, else English.
/// It gives no confidence per word. Screen perception plan, Week 1 (16 Dec 2026).
/// </summary>
public sealed class WinRtOcrReader : IScreenTextReader
{
    public const string EngineName = "windows.media.ocr";

    private readonly OcrEngine _engine;

    private WinRtOcrReader(OcrEngine engine) => _engine = engine;

    public string Engine => EngineName;

    /// <summary>The OCR language in use ("en-US").</summary>
    public string Language => _engine.RecognizerLanguage.LanguageTag;

    /// <summary>Null (with a reason) when no OCR language is installed.</summary>
    public static WinRtOcrReader? TryCreate(out string? why)
    {
        why = null;
        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.TryCreateFromLanguage(new global::Windows.Globalization.Language("en-US"));
            if (engine is null)
            {
                why = "no OCR language is installed (Settings > Time & language > Language: add the language's optical character recognition feature)";
                return null;
            }
            return new WinRtOcrReader(engine);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or TypeLoadException or PlatformNotSupportedException)
        {
            why = $"Windows OCR is not available ({e.Message})";
            return null;
        }
    }

    public async Task<ScreenTextRead> ReadAsync(nint window, double imageScale, CancellationToken cancel)
    {
        var area = WindowCapture.FrameOf(window);
        var image = WindowCapture.Capture(area, window, imageScale, (int)OcrEngine.MaxImageDimension);
        var started = Stopwatch.StartNew();
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(image.Bgra.AsBuffer(), BitmapPixelFormat.Bgra8, image.Width, image.Height, BitmapAlphaMode.Ignore);
        var result = await _engine.RecognizeAsync(bitmap).AsTask(cancel).ConfigureAwait(false);
        var lines = new List<TextLine>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            var words = line.Words
                .Select(w => new TextWord(w.Text, ScreenRect.FromImage(w.BoundingRect.X, w.BoundingRect.Y, w.BoundingRect.Width, w.BoundingRect.Height,
                    area[0], area[1], image.Scale), null))
                .ToList();
            if (words.Count == 0) continue;
            lines.Add(new TextLine(line.Text, ScreenRect.Union(words.Select(w => w.Rect))!, words));
        }
        return new ScreenTextRead
        {
            Engine = EngineName,
            Area = area,
            ImageScale = image.Scale,
            Lines = lines,
            CaptureMs = image.CaptureMs,
            OcrMs = started.ElapsedMilliseconds,
            Window = window,
        };
    }
}
