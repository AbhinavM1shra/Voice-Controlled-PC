using System.Diagnostics;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Assist;

namespace Assistant.Bench;

/// <summary>
/// Block 6b's eyes for the desktop benches, as Assistant.Voice's session gives them (vision on
/// demand, 17 Dec 2026): the snapshot's window as a JPEG with its controls' numbers, and the same
/// window read with OCR. Simpler than the session's: no OCR cache, each look reads afresh.
/// </summary>
public sealed class BenchEyes(UnderstandData data, LiveScreenModel screen, WindowsPlatform windows, IScreenTextReader? ocr, IScreenImager imager)
{
    public async Task<SlmImage?> LookAsync(ScreenSnapshot snapshot, CancellationToken cancel)
    {
        var window = WindowOf(snapshot);
        if (window == 0) return null;
        var vision = data.Config.Slm.Vision;
        var watch = Stopwatch.StartNew();
        var reading = ocr is null ? null : ReadAsync(window, cancel);
        var image = await imager.CaptureAsync(window, ImageMarks.Pick(snapshot, vision.MaxMarks), vision.MaxImageWidth, vision.JpegQuality, cancel).ConfigureAwait(false);
        IReadOnlyList<SlmTextLine> text = [];
        long textMs = 0;
        if (reading is not null)
        {
            var budget = Math.Min(data.Config.Perception.TimeoutMs, vision.CaptureTimeoutMs - 40) - watch.ElapsedMilliseconds;
            try
            {
                if (budget > 0 && await reading.WaitAsync(TimeSpan.FromMilliseconds(budget), cancel).ConfigureAwait(false) is { } read && (read.Window == 0 || read.Window == window))
                {
                    text = Lines(read);
                    textMs = watch.ElapsedMilliseconds;
                }
            }
            catch (Exception)
            {
                // OCR is an aid here: any failure leaves the image without words
            }
        }
        return new SlmImage(image.Jpeg, image.Width, image.Height, image.Area, image.Scale, snapshot.SnapshotId)
        {
            Marks = image.Marks,
            CaptureMs = image.CaptureMs + image.EncodeMs,
            PointScale = vision.PointScale,
            Text = text,
            TextMs = textMs,
        };
    }

    public async Task<SlmImage?> ReadTextAsync(ScreenSnapshot snapshot, CancellationToken cancel)
    {
        var window = WindowOf(snapshot);
        if (window == 0 || ocr is null) return null;
        var watch = Stopwatch.StartNew();
        ScreenTextRead read;
        try
        {
            read = await ReadAsync(window, cancel).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
        var text = Lines(read);
        if (text.Count == 0 || read.Area is not { Count: 4 } area) return null;
        return new SlmImage([], area[2], area[3], area, 1, snapshot.SnapshotId)
        {
            PointScale = data.Config.Slm.Vision.PointScale,
            Text = text,
            TextMs = watch.ElapsedMilliseconds,
        };
    }

    private async Task<ScreenTextRead> ReadAsync(nint window, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(data.Config.Perception.TimeoutMs);
        return await ocr!.ReadAsync(window, 1, limit.Token).ConfigureAwait(false);
    }

    private static List<SlmTextLine> Lines(ScreenTextRead read) =>
        [.. read.Lines.Select(l => new SlmTextLine(l.Text, l.Rect, [.. l.Words.Select(w => new SlmTextWord(w.Text, w.Rect))]))];

    /// <summary>The window the snapshot was read from, else the window in front when it is the same app; 0 when neither.</summary>
    private nint WindowOf(ScreenSnapshot snapshot)
    {
        var window = screen.WindowOf(snapshot.SnapshotId);
        if (window != 0) return window;
        var manager = windows.Platform.Windows;
        var front = manager.Foreground();
        var process = Path.GetFileNameWithoutExtension(snapshot.FocusedApp.Process);
        return front != 0 && string.Equals(manager.ProcessName(manager.ProcessIdOf(front)), process, StringComparison.OrdinalIgnoreCase) ? front : 0;
    }
}
