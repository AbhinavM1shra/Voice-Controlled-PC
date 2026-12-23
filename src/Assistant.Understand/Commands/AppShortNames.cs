using System.Text.Json;
using System.Text.Json.Serialization;
using Assistant.Understand.Files;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <param name="App">The app's name, as in the list of installed apps.</param>
/// <param name="Say">What the user says for it: "mail".</param>
public sealed record AppShortName([property: JsonPropertyName("app")] string App, [property: JsonPropertyName("say")] string Say);

/// <summary>
/// The user's own names for apps (24 Dec 2026), in app-names.json: "open mail" opens Outlook. They join understand.yaml
/// app_aliases when the settings load, so a change counts from the engine's next start. Thread-safe, and no change waits for
/// the disk.
/// </summary>
public sealed class AppShortNames
{
    public const string FileName = "app-names.json";

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Lock _lock = new();
    private readonly UserFile? _file;
    private readonly List<AppShortName> _names = [];
    private int _version;

    /// <param name="path">Null: memory only.</param>
    public AppShortNames(string? path)
    {
        if (path is null) return;
        _file = new UserFile(path);
        try
        {
            if (_file.Read() is { } text) _names.AddRange((JsonSerializer.Deserialize<List<AppShortName>>(text) ?? []).Where(n => n is { App.Length: > 0 } && TextNorm.Simplify(n.Say ?? "").Length > 0));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _file.SetAside();
            CouldNotBeRead = true;
        }
    }

    /// <summary>The list started empty because of the file; false again after a change, which writes a new one.</summary>
    public bool CouldNotBeRead { get; private set; }

    /// <summary>In the order they were added.</summary>
    public IReadOnlyList<AppShortName> All
    {
        get { lock (_lock) return [.. _names]; }
    }

    /// <summary>Goes up at every change.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>Something in it changed. Raised on the thread that changed it.</summary>
    public event Action? Changed;

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Saved => _file?.Written ?? Task.CompletedTask;

    /// <summary>Adds a name, in the place of the one it replaces. The same words for another app are taken away from that one.</summary>
    /// <param name="old">The one that is being changed; null: a new one.</param>
    public void Set(AppShortName? old, AppShortName now)
    {
        lock (_lock)
        {
            var at = old is null ? -1 : _names.IndexOf(old);
            if (at >= 0) _names[at] = now;
            else _names.Add(now);
            _names.RemoveAll(n => !ReferenceEquals(n, now) && IsSame(n.Say, now.Say));
            Save();
        }
        Changed?.Invoke();
    }

    public bool Remove(AppShortName name)
    {
        lock (_lock)
        {
            if (!_names.Remove(name)) return false;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Forgets all of them, and takes the file away.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _names.Clear();
            Interlocked.Increment(ref _version);
            _file?.Write(null);
        }
        Changed?.Invoke();
    }

    /// <summary>These and the ones in data/, for the settings: the user's win.</summary>
    public IReadOnlyDictionary<string, string> With(IReadOnlyDictionary<string, string> aliases)
    {
        var all = new Dictionary<string, string>(aliases, StringComparer.Ordinal);
        foreach (var name in All) all[TextNorm.Simplify(name.Say)] = name.App;
        return all;
    }

    public static bool IsSame(string one, string other) => TextNorm.Simplify(one) == TextNorm.Simplify(other);

    private void Save()
    {
        Interlocked.Increment(ref _version);
        CouldNotBeRead = false;
        _file?.Write(JsonSerializer.Serialize(_names, Readable));
    }
}
