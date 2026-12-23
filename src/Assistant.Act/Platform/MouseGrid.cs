namespace Assistant.Act.Platform;

/// <summary>
/// Screen perception, Week 3 (16 Dec 2026): the mouse grid, for what neither UI Automation nor
/// OCR can name (a canvas, an icon with no label, a spot in a picture). "show grid" lays a 3 x 3
/// grid numbered 1-9 over the window in front; saying a number zooms into that cell with a new
/// 3 x 3; "click N" clicks the centre of cell N. No Windows calls here: the overlay draws it and
/// the pointer clicks. Thread-safe.
/// </summary>
public sealed class MouseGrid
{
    /// <summary>Cells per side.</summary>
    public const int Side = 3;

    /// <summary>A cell narrower or shorter than this (physical pixels) is not split again: saying its number clicks it.</summary>
    public const int MinCell = 24;

    /// <summary>Zooms at most this many times.</summary>
    public const int MaxLevels = 5;

    private readonly Lock _lock = new();
    private IReadOnlyList<int>? _area;
    private int _level;
    private nint _window;

    /// <summary>The area the grid covers now ([x, y, width, height]), or null when there is no grid.</summary>
    public IReadOnlyList<int>? Area
    {
        get { lock (_lock) return _area; }
    }

    /// <summary>How many times it has zoomed in (0: the whole window).</summary>
    public int Level
    {
        get { lock (_lock) return _level; }
    }

    /// <summary>The window the grid was laid over.</summary>
    public nint Window
    {
        get { lock (_lock) return _window; }
    }

    public bool IsActive => Area is not null;

    /// <summary>Lays the grid over <paramref name="area"/> (the window's visible part) and returns its cells.</summary>
    public IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> Start(nint window, IReadOnlyList<int> area)
    {
        if (!ScreenRect.IsUsable(area)) throw new ArgumentException("The grid needs an area with a size.", nameof(area));
        lock (_lock)
        {
            _area = [.. area];
            _level = 0;
            _window = window;
            return Cells(_area);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _area = null;
            _level = 0;
            _window = 0;
        }
    }

    /// <summary>Cell <paramref name="number"/> (1-9, left to right, top to bottom) of the grid now, or null.</summary>
    public IReadOnlyList<int>? Cell(int number)
    {
        lock (_lock) return _area is { } area ? CellOf(area, number) : null;
    }

    /// <summary>Cell <paramref name="number"/> can be split once more (big enough, not too deep).</summary>
    public bool CanZoom(int number)
    {
        lock (_lock)
        {
            if (_area is not { } area || _level >= MaxLevels || CellOf(area, number) is not { } cell) return false;
            return cell[2] / Side >= MinCell && cell[3] / Side >= MinCell;
        }
    }

    /// <summary>Zooms into cell <paramref name="number"/> and returns the new cells, or null when it cannot (<see cref="CanZoom"/>).</summary>
    public IReadOnlyList<(int Number, IReadOnlyList<int> Rect)>? Zoom(int number)
    {
        lock (_lock)
        {
            if (_area is not { } area || _level >= MaxLevels || CellOf(area, number) is not { } cell || cell[2] / Side < MinCell || cell[3] / Side < MinCell) return null;
            _area = cell;
            _level++;
            return Cells(cell);
        }
    }

    /// <summary>The 9 cells of <paramref name="area"/>, numbered 1-9; the last row and column take the pixels left over.</summary>
    public static IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> Cells(IReadOnlyList<int> area)
    {
        var cells = new List<(int, IReadOnlyList<int>)>(Side * Side);
        for (var n = 1; n <= Side * Side; n++) cells.Add((n, CellOf(area, n)!));
        return cells;
    }

    private static int[]? CellOf(IReadOnlyList<int> area, int number)
    {
        if (number is < 1 or > Side * Side) return null;
        var row = (number - 1) / Side;
        var column = (number - 1) % Side;
        int Edge(int start, int length, int i) => start + (int)Math.Round(length * i / (double)Side);
        var x0 = Edge(area[0], area[2], column);
        var x1 = Edge(area[0], area[2], column + 1);
        var y0 = Edge(area[1], area[3], row);
        var y1 = Edge(area[1], area[3], row + 1);
        return [x0, y0, x1 - x0, y1 - y0];
    }
}
