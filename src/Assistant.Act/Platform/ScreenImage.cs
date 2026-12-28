using Assistant.Contracts;

namespace Assistant.Act.Platform;

/// <summary>A control's number drawn on the image, and where the control is on screen ([x, y, width, height], physical pixels).</summary>
public sealed record ImageMark(int Number, IReadOnlyList<int> Rect);

/// <summary>
/// Vision, Week 2 (17 Dec 2026): the window in front as a JPEG with a number drawn on each control,
/// for the vision model. Memory only: never written to disk or logged.
/// </summary>
/// <param name="Area">The screen area shown, [x, y, width, height] in physical pixels (the window's visible frame).</param>
/// <param name="Scale">Image pixels per screen pixel (1 or less).</param>
/// <param name="Marks">The numbers that were drawn (marks outside the window are left out).</param>
public sealed record MarkedImage(byte[] Jpeg, int Width, int Height, IReadOnlyList<int> Area, double Scale, IReadOnlyList<int> Marks)
{
    public long CaptureMs { get; init; }

    public long EncodeMs { get; init; }
}

/// <summary>Captures a window and draws numbered marks on it. The implementation lives in Assistant.Perception (GDI+).</summary>
public interface IScreenImager
{
    /// <summary>
    /// Captures the visible part of <paramref name="window"/>, scaled down to at most
    /// <paramref name="maxWidth"/> pixels wide, draws <paramref name="marks"/> and encodes a JPEG.
    /// Throws InvalidOperationException when the window cannot be captured (minimised, gone).
    /// </summary>
    Task<MarkedImage> CaptureAsync(nint window, IReadOnlyList<ImageMark> marks, int maxWidth, int jpegQuality, CancellationToken cancel);
}

/// <summary>Vision, Week 2: which controls get a number on the image.</summary>
public static class ImageMarks
{
    /// <summary>
    /// The snapshot's controls that can be acted on (a pattern, or read off the screen by OCR) and
    /// have a place on screen, as numbers (c14 -> 14), in the snapshot's order, at most
    /// <paramref name="max"/>. The window itself (c1) is not marked. 23 Dec 2026: more controls that share a
    /// name get the numbers left over, so they never push out one with a name of its own.
    /// </summary>
    public static IReadOnlyList<ImageMark> Pick(ScreenSnapshot snapshot, int max)
    {
        var all = snapshot.Controls
            .Where(c => !c.Patterns.Contains(ControlPattern.Window) && (c.Patterns.Count > 0 || c.Source is not null) && c.Enabled && ScreenRect.IsUsable(c.Rect))
            .Select((c, i) => (Control: c, Number: Number(c.Id), Order: i))
            .Where(x => x.Number > 1)
            .ToList();
        if (all.Count > max)
        {
            var firsts = all.DistinctBy(x => (x.Control.Name.ToLowerInvariant(), x.Control.ControlType, x.Control.Landmark)).Select(x => x.Order).ToHashSet();
            all = [.. all.OrderBy(x => firsts.Contains(x.Order) ? 0 : 1).ThenBy(x => x.Order).Take(max).OrderBy(x => x.Order)];
        }
        return [.. all.Select(x => new ImageMark(x.Number, x.Control.Rect))];
    }

    /// <summary>c14 -> 14; 0 when the id is not of that form.</summary>
    public static int Number(string id) =>
        id.Length > 1 && id[0] == 'c' && int.TryParse(id.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>A mark's rect in image pixels, or null when it is not inside the image at all.</summary>
    public static (int X, int Y, int W, int H)? OnImage(IReadOnlyList<int> rect, IReadOnlyList<int> area, double scale, int width, int height)
    {
        var x = (int)Math.Round((rect[0] - area[0]) * scale);
        var y = (int)Math.Round((rect[1] - area[1]) * scale);
        var w = Math.Max(1, (int)Math.Round(rect[2] * scale));
        var h = Math.Max(1, (int)Math.Round(rect[3] * scale));
        if (x >= width || y >= height || x + w <= 0 || y + h <= 0) return null;
        return (x, y, w, h);
    }
}
