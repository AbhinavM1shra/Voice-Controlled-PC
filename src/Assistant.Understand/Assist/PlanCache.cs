using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// Phase 1 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026), slm.plan_cache: plans that ran to
/// the end with every step done and none failing its check, by the words, the app in front and the
/// kind of field that had focus. The same request on the same kind of screen then runs the same
/// plan again at once, with no model call. A cached plan whose step fails is forgotten. Kept in
/// memory, and in a file when given one (%LOCALAPPDATA%\VoiceAccess\plan-cache.json in the app),
/// on this PC only. Plans that clicked by a number or a point on an image are never kept.
/// </summary>
public sealed class PlanCache(string? path = null, int capacity = PlanCache.DefaultCapacity)
{
    public const int DefaultCapacity = 500;

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceAccess", "plan-cache.json");

    private readonly object _gate = new();
    private Dictionary<string, Entry>? _entries;

    private sealed class Entry
    {
        public List<JsonObject> Steps { get; set; } = [];
        public int Runs { get; set; }
        public DateTime LastUsed { get; set; }
    }

    /// <summary>"open notepad and type hello|notepad|none": the words simplified, the app's process, the focused field's kind.</summary>
    public static string Key(string heard, ScreenSnapshot screen) =>
        $"{TextNorm.Simplify(heard)}|{Path.GetFileNameWithoutExtension(screen.FocusedApp.Process).ToLowerInvariant()}|{(screen.FocusedField is { } f ? ContractEnum.ToWire(f.Kind) : "none")}";

    /// <summary>Whether a plan can be kept: no step that points into a picture or asks.</summary>
    public static bool Keepable(IReadOnlyList<PlannedStep> steps) =>
        steps.Count > 0 && steps.All(s => !SlmPlanner.VisionToolNames.Contains(s.Tool) && s.Tool is not (SlmPlanner.AskUser or SlmPlanner.UiFind or SlmPlanner.Look));

    public IReadOnlyList<PlannedStep>? Find(string key)
    {
        lock (_gate)
        {
            if (!Entries().TryGetValue(key, out var entry)) return null;
            entry.LastUsed = DateTime.UtcNow;
            return [.. entry.Steps.Select(s => new PlannedStep(s["tool"]!.GetValue<string>(), (JsonObject)s["args"]!.DeepClone()))];
        }
    }

    public void Keep(string key, IReadOnlyList<PlannedStep> steps)
    {
        if (!Keepable(steps)) return;
        lock (_gate)
        {
            var entries = Entries();
            var runs = entries.TryGetValue(key, out var old) ? old.Runs : 0;
            entries[key] = new Entry
            {
                Steps = [.. steps.Select(s => new JsonObject { ["tool"] = s.Tool, ["args"] = s.Args.DeepClone() })],
                Runs = runs + 1,
                LastUsed = DateTime.UtcNow,
            };
            while (entries.Count > capacity) entries.Remove(entries.MinBy(e => e.Value.LastUsed).Key);
            Save();
        }
    }

    public void Forget(string key)
    {
        lock (_gate)
        {
            if (Entries().Remove(key)) Save();
        }
    }

    public int Count
    {
        get
        {
            lock (_gate) return Entries().Count;
        }
    }

    private Dictionary<string, Entry> Entries()
    {
        if (_entries is not null) return _entries;
        _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (path is null || !File.Exists(path)) return _entries;
        try
        {
            var read = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path));
            if (read is not null) foreach (var (k, v) in read) _entries[k] = v;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A damaged file starts the cache afresh.
        }
        return _entries;
    }

    private void Save()
    {
        if (path is null || _entries is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(_entries));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept in memory only.
        }
    }
}
