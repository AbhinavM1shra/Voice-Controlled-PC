using System.Text.Json;

namespace Assistant.Understand.Dictation;

/// <param name="At">When it was dictated.</param>
/// <param name="App">The app it was meant for.</param>
/// <param name="Text">As it was typed, or would have been.</param>
public sealed record HistoryEntry(DateTimeOffset At, string App, string Text);

/// <summary>
/// The last dictations (20 Dec 2026, understand.yaml dictation.history), so one that went nowhere is
/// not lost: "type that again", the shortcut, and "history" in the console. In memory only, unless
/// dictation.history_on_disk is on: then one JSON line each in a file in the user's own profile, for
/// dictation.history_days days. Never holds what was said into a password field (the caller's check).
/// </summary>
public sealed class DictationHistory
{
    private readonly Lock _lock = new();
    private readonly List<HistoryEntry> _entries = [];
    private readonly int _keep;
    private readonly string? _path;
    private readonly TimeSpan _maxAge;
    private readonly TimeProvider _time;

    /// <param name="path">Null: memory only.</param>
    public DictationHistory(int keep, string? path = null, int days = 7, TimeProvider? time = null)
    {
        _keep = keep;
        _path = path;
        _maxAge = TimeSpan.FromDays(days);
        _time = time ?? TimeProvider.System;
        if (_path is not null) Load();
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceAccess", "dictation-history.jsonl");

    /// <summary>Newest first.</summary>
    public IReadOnlyList<HistoryEntry> Entries
    {
        get { lock (_lock) return [.. Enumerable.Reverse(_entries)]; }
    }

    public HistoryEntry? Last
    {
        get { lock (_lock) return _entries.Count > 0 ? _entries[^1] : null; }
    }

    public void Add(string app, string text)
    {
        if (_keep <= 0 || string.IsNullOrWhiteSpace(text)) return;
        lock (_lock)
        {
            _entries.Add(new HistoryEntry(_time.GetUtcNow(), app, text.Trim(' ')));
            Trim();
            Save();
        }
    }

    /// <summary>Forgets everything, on disk too.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            Save();
        }
    }

    private void Trim()
    {
        if (_path is not null) _entries.RemoveAll(e => _time.GetUtcNow() - e.At > _maxAge);
        if (_entries.Count > _keep) _entries.RemoveRange(0, _entries.Count - _keep);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            foreach (var line in File.ReadLines(_path))
            {
                try
                {
                    if (JsonSerializer.Deserialize<HistoryEntry>(line) is { Text: not null } entry) _entries.Add(entry);
                }
                catch (JsonException) { } // a line cut short
            }
            var before = _entries.Count;
            Trim();
            if (_entries.Count != before) Save(); // what is too old goes from the disk at once
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            if (_entries.Count == 0)
            {
                File.Delete(_path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllLines(_path + ".tmp", _entries.Select(e => JsonSerializer.Serialize(e)));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it is still in memory
    }
}
