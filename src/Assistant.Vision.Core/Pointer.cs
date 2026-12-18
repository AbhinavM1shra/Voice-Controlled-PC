using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// A control on screen as the vision lane keeps it (Step 2): Block 12's name, type and rectangle, and whether it is
/// something a person can point at and act on (a button, a menu item, a tab, a list item; not a pane or a toolbar).
/// </summary>
/// <param name="Rect">[x, y, width, height], screen pixels.</param>
public sealed record ControlRef(string Name, string ControlType, IReadOnlyList<int> Rect, IReadOnlyList<ControlPattern> Patterns, bool Enabled)
{
    public int X => Rect[0];
    public int Y => Rect[1];
    public int Width => Rect[2];
    public int Height => Rect[3];

    public (int X, int Y) Centre => (Rect[0] + Rect[2] / 2, Rect[1] + Rect[3] / 2);

    public long Area => (long)Math.Max(0, Rect[2]) * Math.Max(0, Rect[3]);

    public bool Contains(int x, int y) => x >= Rect[0] && y >= Rect[1] && x < Rect[0] + Rect[2] && y < Rect[1] + Rect[3];

    /// <summary>Distance from the point to the rectangle (0 inside): snapping measures this, not the distance to the centre.</summary>
    public double DistanceTo(double x, double y)
    {
        var dx = Math.Max(Math.Max(Rect[0] - x, 0), x - (Rect[0] + Rect[2]));
        var dy = Math.Max(Math.Max(Rect[1] - y, 0), y - (Rect[1] + Rect[3]));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Named, with a usable rectangle, and either a kind people act on or a pattern that acts.</summary>
    public bool Targetable => Name.Length > 0 && Rect.Count == 4 && Rect[2] > 0 && Rect[3] > 0 && ControlKinds.IsTargetable(ControlType, Patterns);

    /// <summary>Same control in another read: same name and type, and a rectangle within a few pixels.</summary>
    public bool SameAs(ControlRef other, int tolerance = 4) =>
        Name == other.Name && ControlType == other.ControlType && Rect.Count == 4 && other.Rect.Count == 4
        && Enumerable.Range(0, 4).All(i => Math.Abs(Rect[i] - other.Rect[i]) <= tolerance);

    public static ControlRef Of(ControlInfo control) => new(control.Name, control.ControlType, control.Rect, control.Patterns, control.Enabled);
}

/// <summary>Which UI Automation control types count as things to point at.</summary>
public static class ControlKinds
{
    /// <summary>Containers and decoration: never the "this" of "click this" unless they have a pattern that acts.</summary>
    private static readonly HashSet<string> Containers = new(StringComparer.Ordinal)
    {
        "Window", "Pane", "Group", "Document", "List", "Tree", "Table", "DataGrid", "Tab", "ToolBar", "MenuBar", "Menu",
        "StatusBar", "TitleBar", "ScrollBar", "Header", "Separator", "Thumb", "AppBar", "SemanticZoom", "Custom", "Text", "Image",
    };

    public static bool IsTargetable(string controlType, IReadOnlyList<ControlPattern> patterns) =>
        !Containers.Contains(controlType)
        || patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.SelectionItem or ControlPattern.ExpandCollapse);

    /// <summary>Items a click selects and a double click opens (files in Explorer, rows): Invoke on them opens.</summary>
    public static bool IsItem(string controlType) => controlType is "ListItem" or "TreeItem" or "DataItem";

    /// <summary>"The Bold button", "the File menu item": the type in words, for questions and "what is this".</summary>
    public static string Words(string controlType) => controlType switch
    {
        "Button" or "SplitButton" => "button",
        "MenuItem" => "menu item",
        "TabItem" => "tab",
        "ListItem" or "DataItem" => "item",
        "TreeItem" => "tree item",
        "Hyperlink" => "link",
        "CheckBox" => "check box",
        "RadioButton" => "option",
        "ComboBox" => "drop-down",
        "Edit" => "text box",
        "Slider" => "slider",
        "Spinner" => "spinner",
        "Text" => "text",
        "Image" => "picture",
        _ => controlType.ToLowerInvariant(),
    };

    /// <summary>"the Bold button".</summary>
    public static string Describe(ControlRef control) => $"the {control.Name} {Words(control.ControlType)}";
}

/// <summary>One pointer position at one moment, and the control under it then (null: nothing to point at there).</summary>
/// <param name="TMs">App clock, the one word times are on.</param>
public readonly record struct PointerSample(long TMs, int X, int Y, PointerSource Source, ControlRef? Control);

/// <summary>
/// The last deixis.history_s of pointer samples (Step 2), at about deixis.sample_hz: "click this" looks back to the
/// samples around its word. The mouse feeds it with --gesture=mouse; with the camera on, the head pointer too
/// (Step 7): whichever moved last is the source. Thread-safe.
/// </summary>
public sealed class PointerHistory(double historyS, int sampleHz)
{
    private readonly Lock _gate = new();
    private readonly PointerSample[] _ring = new PointerSample[Math.Max(16, (int)Math.Ceiling(historyS * sampleHz * 1.5))];
    private readonly long _keepMs = (long)(historyS * 1000);
    private int _start;
    private int _count;
    private readonly Dictionary<PointerSource, (int X, int Y)> _lastAt = [];

    /// <summary>
    /// The source that moved last (Step 7): a sample moved when it is not where that source's own last sample was
    /// (a still mouse sampled between head moves did not move). Null before any sample.
    /// </summary>
    public PointerSource? LastMoved { get; private set; }

    public int Count
    {
        get { lock (_gate) return _count; }
    }

    public void Add(PointerSample sample)
    {
        lock (_gate)
        {
            if (!_lastAt.TryGetValue(sample.Source, out var at) || at != (sample.X, sample.Y)) LastMoved = sample.Source;
            _lastAt[sample.Source] = (sample.X, sample.Y);
            if (_count == _ring.Length)
            {
                _start = (_start + 1) % _ring.Length;
                _count--;
            }
            _ring[(_start + _count) % _ring.Length] = sample;
            _count++;
            // Older than the history: gone.
            while (_count > 0 && sample.TMs - _ring[_start].TMs > _keepMs)
            {
                _start = (_start + 1) % _ring.Length;
                _count--;
            }
        }
    }

    /// <summary>The samples with from &lt;= time &lt;= to, oldest first; only <paramref name="source"/>'s when given.</summary>
    public IReadOnlyList<PointerSample> Between(long fromMs, long toMs, PointerSource? source = null)
    {
        var found = new List<PointerSample>();
        lock (_gate)
        {
            for (var i = 0; i < _count; i++)
            {
                var s = _ring[(_start + i) % _ring.Length];
                if (s.TMs >= fromMs && s.TMs <= toMs && (source is null || s.Source == source)) found.Add(s);
            }
        }
        return found;
    }

    /// <summary>
    /// The source that had moved last at <paramref name="atMs"/> (Step 7: "click this" uses that pointer's samples):
    /// the latest sample up to then that was not where its source's previous sample was. Null with no samples.
    /// </summary>
    public PointerSource? MovedLast(long atMs)
    {
        lock (_gate)
        {
            var previous = new Dictionary<PointerSource, (int X, int Y)>();
            PointerSource? moved = null;
            for (var i = 0; i < _count; i++)
            {
                var s = _ring[(_start + i) % _ring.Length];
                if (s.TMs > atMs) break;
                if (!previous.TryGetValue(s.Source, out var at) || at != (s.X, s.Y)) moved = s.Source;
                previous[s.Source] = (s.X, s.Y);
            }
            return moved;
        }
    }

    /// <summary>The newest sample, if any.</summary>
    public PointerSample? Last
    {
        get
        {
            lock (_gate) return _count == 0 ? null : _ring[(_start + _count - 1) % _ring.Length];
        }
    }
}
