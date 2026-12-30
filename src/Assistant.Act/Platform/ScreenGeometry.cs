using Assistant.Contracts;

namespace Assistant.Act.Platform;

/// <summary>
/// One display as Windows reports it, in physical screen pixels (the process is per-monitor DPI
/// aware v2: <see cref="Windows.Dpi"/>), with its scale (1.0 = 96 dpi, 1.5 = 144 dpi).
/// </summary>
/// <param name="Bounds">[x, y, width, height] of the whole monitor.</param>
public sealed record ScreenMonitor(IReadOnlyList<int> Bounds, double Scale);

/// <summary>
/// Screen rectangles as the contract carries them ([x, y, width, height], physical pixels): the one
/// place where UI Automation rects, captured images and overlay windows are lined up (Week 1 of the
/// screen perception plan, 16 Dec 2026). No Win32 here, so all of it is unit tested.
/// </summary>
public static class ScreenRect
{
    public static (double X, double Y) Centre(IReadOnlyList<int> r) => (r[0] + (r[2] / 2.0), r[1] + (r[3] / 2.0));

    public static bool Contains(IReadOnlyList<int> r, double x, double y) =>
        x >= r[0] && x < r[0] + r[2] && y >= r[1] && y < r[1] + r[3];

    public static bool IsUsable(IReadOnlyList<int>? r) => r is { Count: 4 } && r[2] > 0 && r[3] > 0;

    /// <summary>The monitor holding the rect's centre, or -1 when it is on none (off screen).</summary>
    public static int MonitorOf(IReadOnlyList<int> rect, IReadOnlyList<ScreenMonitor> monitors)
    {
        var (x, y) = Centre(rect);
        for (var i = 0; i < monitors.Count; i++)
        {
            if (Contains(monitors[i].Bounds, x, y)) return i;
        }
        return -1;
    }

    /// <summary>Moves a box of the given size so that it lies wholly inside <paramref name="area"/> (top left wins if it cannot fit).</summary>
    public static (int X, int Y) Clamp(int x, int y, int width, int height, IReadOnlyList<int> area)
    {
        var cx = Math.Max(area[0], Math.Min(x, area[0] + area[2] - width));
        var cy = Math.Max(area[1], Math.Min(y, area[1] + area[3] - height));
        return (cx, cy);
    }

    /// <summary>
    /// A rect found in a captured image back on the screen: the image was taken of the screen area
    /// starting at (<paramref name="originX"/>, <paramref name="originY"/>) and scaled by
    /// <paramref name="imageScale"/> (2 = enlarged twice before OCR).
    /// </summary>
    public static int[] FromImage(double x, double y, double width, double height, int originX, int originY, double imageScale = 1)
    {
        var left = (int)Math.Floor(originX + (x / imageScale));
        var top = (int)Math.Floor(originY + (y / imageScale));
        var right = (int)Math.Ceiling(originX + ((x + width) / imageScale));
        var bottom = (int)Math.Ceiling(originY + ((y + height) / imageScale));
        return [left, top, right - left, bottom - top];
    }

    /// <summary>
    /// The parts of <paramref name="area"/> inside <paramref name="windows"/> where <paramref name="shows"/> says so, asked at the
    /// middle of every square of <paramref name="step"/> pixels: one strip for each run of them, a row high (28 Dec 2026).
    /// </summary>
    public static List<int[]> Strips(IReadOnlyList<int> area, IEnumerable<IReadOnlyList<int>> windows, Func<int, int, bool> shows, int step)
    {
        var strips = new List<int[]>();
        foreach (var w in windows)
        {
            int left = Math.Max(area[0], w[0]), right = Math.Min(area[0] + area[2], w[0] + w[2]);
            int top = Math.Max(area[1], w[1]), bottom = Math.Min(area[1] + area[3], w[1] + w[3]);
            for (var y = top; y < bottom; y += step)
            {
                var height = Math.Min(step, bottom - y);
                int[]? run = null;
                for (var x = left; x < right; x += step)
                {
                    var width = Math.Min(step, right - x);
                    if (!shows(x + (width / 2), y + (height / 2))) run = null;
                    else if (run is not null) run[2] += width;
                    else strips.Add(run = [x, y, width, height]);
                }
            }
        }
        return strips;
    }

    /// <summary>The smallest rect holding all of them; null for none.</summary>
    public static int[]? Union(IEnumerable<IReadOnlyList<int>> rects)
    {
        int? left = null, top = null, right = null, bottom = null;
        foreach (var r in rects)
        {
            left = Math.Min(left ?? int.MaxValue, r[0]);
            top = Math.Min(top ?? int.MaxValue, r[1]);
            right = Math.Max(right ?? int.MinValue, r[0] + r[2]);
            bottom = Math.Max(bottom ?? int.MinValue, r[1] + r[3]);
        }
        return left is null ? null : [left.Value, top!.Value, right!.Value - left.Value, bottom!.Value - top.Value];
    }
}

/// <summary>
/// Which of several controls with the same name is meant (25 Dec 2026). Until then the first one in the window was taken: the number stood on one "Share" and
/// another one was pressed.
/// </summary>
public static class SameName
{
    /// <summary>The place of the one that is where <paramref name="at"/> says; -1: none is.</summary>
    /// <param name="places">Of each of them, [x, y, width, height]; null or without a size: it is not to be seen.</param>
    public static int At(IReadOnlyList<IReadOnlyList<int>?> places, (int X, int Y, int Width, int Height) at)
    {
        int[] was = [at.X, at.Y, at.Width, at.Height];
        var (best, most) = (-1, 0.0);
        for (var i = 0; i < places.Count; i++)
        {
            if (places[i] is not { } place || !IsThere(place, was)) continue;
            var fits = Shared(place, was);
            if (fits > most) (best, most) = (i, fits);
        }
        return best;
    }

    /// <summary>The middle of each is in the other: also when it has grown a little, and never the one in the next row.</summary>
    public static bool IsThere(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        if (!ScreenRect.IsUsable(a) || !ScreenRect.IsUsable(b)) return false;
        var ((ax, ay), (bx, by)) = (ScreenRect.Centre(a), ScreenRect.Centre(b));
        return ScreenRect.Contains(a, bx, by) && ScreenRect.Contains(b, ax, ay);
    }

    // The part of both together that both have.
    private static double Shared(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        var width = Math.Min(a[0] + a[2], b[0] + b[2]) - Math.Max(a[0], b[0]);
        var height = Math.Min(a[1] + a[3], b[1] + b[3]) - Math.Max(a[1], b[1]);
        if (width <= 0 || height <= 0) return 0;
        var both = (double)width * height;
        return both / ((double)a[2] * a[3] + (double)b[2] * b[3] - both);
    }
}

/// <summary>One number label of the numbers overlay, in physical screen pixels.</summary>
public sealed record Badge(int Number, int Monitor, int X, int Y, int Width, int Height);

/// <summary>
/// Where the numbers overlay draws each number (show numbers, 16 Dec 2026). The label sits just
/// inside the control's left edge, centred on its height, so it covers the start of the control and
/// not its neighbour; a control smaller than the label gets the label on its top left corner. Labels
/// are kept on the monitor they belong to and grow with its scale. Numbers whose control is on no
/// monitor are left out.
/// </summary>
public static class NumberBadges
{
    /// <summary>Label height at 100% scale, in pixels.</summary>
    public const int BaseHeight = 18;

    /// <summary>Width of one digit at 100% scale.</summary>
    public const int DigitWidth = 8;

    /// <summary>Space left and right of the digits at 100% scale.</summary>
    public const int Padding = 4;

    public static (int Width, int Height) Size(int number, double scale)
    {
        var digits = number.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        return ((int)Math.Round(((2 * Padding) + (digits * DigitWidth)) * scale), (int)Math.Round(BaseHeight * scale));
    }

    /// <summary>The design's label at 100%: 22 high, 7.2 for each digit and 7 beside them.</summary>
    public static (int Width, int Height) DesignSize(int number, double scale)
    {
        var digits = number.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        return ((int)Math.Round((14 + digits * 7.2) * scale), (int)Math.Round(22 * scale));
    }

    /// <summary>
    /// The design's place: in the middle under the control, just over its edge, so that its words can be read. Where that would cover another control or
    /// another label, as in a menu, the label is where <see cref="Place(IReadOnlyList{ValueTuple{int, IReadOnlyList{int}}}, IReadOnlyList{ScreenMonitor})"/> puts it.
    /// </summary>
    public static IReadOnlyList<Badge> PlaceAsDesigned(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers, IReadOnlyList<ScreenMonitor> monitors)
    {
        var badges = new List<Badge>(numbers.Count);
        foreach (var (number, rect) in numbers)
        {
            if (!ScreenRect.IsUsable(rect)) continue;
            var m = ScreenRect.MonitorOf(rect, monitors);
            if (m < 0) continue;
            var monitor = monitors[m];
            var (width, height) = DesignSize(number, monitor.Scale);
            var over = (int)Math.Round(6 * monitor.Scale);
            var (x, y) = (rect[0] + (rect[2] - width) / 2, rect[1] + rect[3] - over);
            var (bx, by) = ScreenRect.Clamp(x, y, width, height, monitor.Bounds);
            // Inside its own control it may cover the edge; the others stay free.
            // One of a list has its label where the others have theirs, also the last one.
            var covers = by != y || numbers.Any(o => o.Number != number && ScreenRect.IsUsable(o.Rect) && !Holds(o.Rect, rect) && !Holds(rect, o.Rect) && IsNextInColumn(o.Rect, rect)) || numbers.Any(o => o.Number != number && ScreenRect.IsUsable(o.Rect) && Meets(o.Rect[0], o.Rect[1], o.Rect[2], o.Rect[3]) && !Holds(o.Rect, rect)) || badges.Any(b => Meets(b.X, b.Y, b.Width, b.Height));
            if (covers) (bx, by) = ScreenRect.Clamp(rect[0], rect[3] >= height ? rect[1] + (rect[3] - height) / 2 : rect[1], width, height, monitor.Bounds);
            badges.Add(new Badge(number, m, bx, by, width, height));

            bool Meets(int ox, int oy, int ow, int oh) => bx < ox + ow && ox < bx + width && by < oy + oh && oy < by + height;
        }
        return badges;

        static bool IsNextInColumn(IReadOnlyList<int> a, IReadOnlyList<int> b) =>
            a[0] < b[0] + b[2] && b[0] < a[0] + a[2] && (Math.Abs(a[1] + a[3] - b[1]) <= 4 || Math.Abs(b[1] + b[3] - a[1]) <= 4);

        // A list around its items, a window around everything: that is not something the label covers.
        static bool Holds(IReadOnlyList<int> outer, IReadOnlyList<int> inner) =>
            outer[0] <= inner[0] && outer[1] <= inner[1] && outer[0] + outer[2] >= inner[0] + inner[2] && outer[1] + outer[3] >= inner[1] + inner[3];
    }

    public static IReadOnlyList<Badge> Place(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers, IReadOnlyList<ScreenMonitor> monitors)
    {
        var badges = new List<Badge>(numbers.Count);
        foreach (var (number, rect) in numbers)
        {
            if (!ScreenRect.IsUsable(rect)) continue;
            var m = ScreenRect.MonitorOf(rect, monitors);
            if (m < 0) continue;
            var monitor = monitors[m];
            var (width, height) = Size(number, monitor.Scale);
            var y = rect[3] >= height ? rect[1] + ((rect[3] - height) / 2) : rect[1];
            var (bx, by) = ScreenRect.Clamp(rect[0], y, width, height, monitor.Bounds);
            badges.Add(new Badge(number, m, bx, by, width, height));
        }
        return badges;
    }
}

/// <summary>
/// Keeps the numbers the user can see (16 Dec 2026). While the numbers overlay is shown, a new
/// snapshot must not renumber what is on screen, or "click 5" would hit another control than the 5
/// the user read. A control still there (same name, type, automation id and rect) keeps its id from
/// the shown snapshot; the rest get the next free numbers, nearest the focus first as before. The
/// window stays c1.
/// </summary>
public static class Numbering
{
    public static IReadOnlyList<ControlInfo> Keep(IReadOnlyList<ControlInfo> fresh, IReadOnlyList<ControlInfo> shown)
    {
        if (shown.Count == 0 || fresh.Count == 0) return fresh;
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in shown) byKey.TryAdd(Key(c), c.Id);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var kept = new (ControlInfo Control, string? Id)[fresh.Count];
        for (var i = 0; i < fresh.Count; i++)
        {
            var id = i == 0 ? "c1" : byKey.TryGetValue(Key(fresh[i]), out var old) && old != "c1" && used.Add(old) ? old : null;
            if (i == 0) used.Add("c1");
            kept[i] = (fresh[i], id);
        }
        var next = shown.Select(c => Number(c.Id)).Append(1).Max() + 1;
        var result = new List<ControlInfo>(fresh.Count);
        foreach (var (control, id) in kept)
        {
            var newId = id;
            while (newId is null || (id is null && used.Contains(newId)))
            {
                newId = $"c{next++}"; // a control new since the numbers were drawn
            }
            if (id is null) used.Add(newId);
            result.Add(control with { Id = newId });
        }
        return [.. result.OrderBy(c => Number(c.Id))];
    }

    public static int Number(string id) => id.StartsWith('c') && int.TryParse(id.AsSpan(1), out var n) ? n : 0;

    private static string Key(ControlInfo c) =>
        $"{c.Name}\u001f{c.ControlType}\u001f{c.AutomationId}\u001f{string.Join(',', c.Rect)}";
}
