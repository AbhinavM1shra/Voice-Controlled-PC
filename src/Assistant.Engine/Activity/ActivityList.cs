using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Assistant.Understand.Files;

namespace Assistant.Voice;

/// <summary>One thing that was said, and what came of it.</summary>
/// <param name="Id">The same for the same line, when more of it gets known.</param>
/// <param name="Did">"Opened Word", "Typed 17 words in Notepad", "Did nothing".</param>
/// <param name="Heard">The words as they were heard.</param>
/// <param name="Answer">"yes" or "no", when it asked first; null: it did not ask, or got no answer.</param>
/// <param name="Text">What was dictated, as it was typed; null: it was no dictation.</param>
/// <param name="Unsure">It did not know well enough what was said.</param>
public sealed record ActivityEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("did")] string Did,
    [property: JsonPropertyName("heard")] string Heard,
    [property: JsonPropertyName("answer"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Answer = null,
    [property: JsonPropertyName("text"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonPropertyName("unsure"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Unsure = false);

/// <summary>
/// What was said and done (stage 4 of the new UI, 24 Dec 2026), for the page Activity. It holds words, so it is apart from the
/// utterance log, which never does. In memory it is the last <see cref="InMemory"/> of this run. Only when the user wants to
/// keep the list it is also in a file, one line for each thing, for as many days as they chose. Thread-safe, and nobody waits
/// for the disk.
/// </summary>
public sealed class ActivityList : IDisposable
{
    public const string FileName = "activity.jsonl";
    public const int InMemory = 200;

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string? _path;
    private readonly TimeProvider _time;
    private readonly ITimer _daily;
    private readonly Lock _gate = new();
    /// <summary>The oldest first.</summary>
    private readonly List<ActivityEntry> _entries = [];
    private readonly HashSet<string> _ofThisRun = [];
    private bool _keeps;
    private int _days = 30;
    private Task _work = Task.CompletedTask;
    private string? _saveProblem, _readProblem;
    /// <summary>The lines that are not in the file yet, or have changed since.</summary>
    private readonly HashSet<string> _waiting = [];

    /// <param name="path">The file for a list that is kept; null: it can't be kept.</param>
    public ActivityList(string? path, TimeProvider? time = null)
    {
        (_path, _time) = (path, time ?? TimeProvider.System);
        // Often enough that a PC that sleeps at night doesn't miss a day.
        _daily = _time.CreateTimer(_ => DropOld(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    /// <summary>The newest first.</summary>
    public IReadOnlyList<ActivityEntry> All
    {
        get
        {
            lock (_gate)
            {
                var all = _entries.ToArray();
                Array.Reverse(all);
                return all;
            }
        }
    }

    /// <summary>What went wrong with the file, for the user to read; null: nothing.</summary>
    public string? Problem
    {
        get
        {
            lock (_gate) return _saveProblem ?? _readProblem;
        }
    }

    /// <summary><see cref="All"/> or <see cref="Problem"/> is another one. Raised on any thread, which must not be made to wait.</summary>
    public event Action? Changed;

    /// <summary>Done when everything so far is on the disk.</summary>
    public Task Saved
    {
        get
        {
            lock (_gate) return _work;
        }
    }

    /// <summary>
    /// Keeps the list in its file from now on, with what is in it already; or deletes the file and keeps only this run in memory.
    /// </summary>
    public void Keep(bool on, int days)
    {
        lock (_gate)
        {
            var before = _keeps;
            (_keeps, _days) = (on && _path is not null, days);
            if (_keeps && !before)
            {
                _isRead = false;
                Do(Load);
            }
            else if (_keeps) Do(DropOldNow);
            else
            {
                if (before) Forget(_entries.Where(e => !_ofThisRun.Contains(e.Id)));
                Trim();
                // Also at the start: one that was left behind when it could not be deleted.
                Do(Delete);
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Adds a line, or takes the place of the one with the same id.</summary>
    public void Put(ActivityEntry entry)
    {
        lock (_gate)
        {
            // Nearly always one of the last.
            var at = _entries.FindLastIndex(e => e.Id == entry.Id);
            if (at >= 0) _entries[at] = entry;
            else if (_ofThisRun.Add(entry.Id)) _entries.Add(entry);
            else return; // it was deleted meanwhile, and stays deleted
            Trim();
            if (_keeps)
            {
                _waiting.Add(entry.Id);
                Do(AppendWaiting);
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Empties the list and its file.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            // Also when the file is still being read, or could not be read until now: what is in it doesn't come back.
            _isOldGone = true;
            // All that is there by then: something can be said at this very moment.
            Do(() =>
            {
                if (_keeps) Rewrite();
                else Delete();
                _isOldGone = false;
            });
        }
        Changed?.Invoke();
    }

    /// <summary>Writes all of it into a file of the user's choice, as a table that Excel opens.</summary>
    /// <exception cref="IOException">It can't be written. The same goes for UnauthorizedAccessException.</exception>
    public void SaveTo(string path)
    {
        var rows = All.Select(e => (IReadOnlyList<string>)
            [e.At.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), e.At.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture), e.Did, e.Heard, e.Answer ?? "", e.Text ?? ""]);
        // With the mark that tells Excel it is UTF-8, or it reads ₹ and Hindi wrong.
        File.WriteAllText(path, Csv.Write([["Date", "Time", "What it did", "What it heard", "Your answer", "Dictated text"], .. rows]), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public void Dispose() => _daily.Dispose();

    // Under the lock.
    private void Trim()
    {
        if (!_keeps && _entries.Count > InMemory) _entries.RemoveRange(0, _entries.Count - InMemory);
    }

    private void Forget(IEnumerable<ActivityEntry> which)
    {
        var gone = which.Select(e => e.Id).ToHashSet();
        _entries.RemoveAll(e => gone.Contains(e.Id));
    }

    /// <summary>One thing after another, never on the caller's thread.</summary>
    private void Do(Action work)
    {
        lock (_gate)
        {
            _work = _work.ContinueWith(_ =>
            {
                string? problem = null;
                try
                {
                    // What is not in the file because of a problem before comes with the next line.
                    if (_saveProblem is not null)
                    {
                        // When the old lines could not even be read, they must not be written over.
                        if (_isRead) Rewrite();
                        else Load();
                    }
                    work();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    problem = $"Your list could not be saved. {UserFile.Why(e)}";
                }
                lock (_gate)
                {
                    if (problem == _saveProblem) return;
                    _saveProblem = problem;
                }
                Changed?.Invoke();
            }, TaskScheduler.Default);
        }
    }

    private volatile bool _isOldGone;

    private void Load()
    {
        var old = new List<ActivityEntry>();
        var lines = 0;
        if (File.Exists(_path))
        {
            foreach (var line in UserFile.Patiently(() => File.ReadAllLines(_path!)))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                lines++;
                if (Parse(line) is not { } entry) continue; // one cut short
                // More of it got known later: the last line with an id counts, in the place of the first.
                var at = old.FindLastIndex(e => e.Id == entry.Id);
                if (at >= 0) old[at] = entry;
                else old.Add(entry);
            }
            if (lines > 0 && old.Count == 0)
            {
                File.Move(_path!, _path + ".bad", overwrite: true);
                lock (_gate) _readProblem = $"Your list could not be read, so it starts empty. The old file is kept as {FileName}.bad.";
            }
        }
        lock (_gate)
        {
            if (_isOldGone) old.Clear();
            var now = _entries.Select(e => e.Id).ToHashSet();
            _entries.InsertRange(0, old.Where(e => !now.Contains(e.Id)));
        }
        _isRead = true;
        DropOldNow();
        Rewrite();
        Changed?.Invoke();
    }

    // What is in the file is in the list, too. Only what Do runs touches it, and Keep before that.
    private volatile bool _isRead;

    private static ActivityEntry? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<ActivityEntry>(line) is { Id: not null, Did: not null, Heard: not null } entry ? entry : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void DropOld()
    {
        lock (_gate)
            if (_keeps) Do(DropOldNow);
    }

    private void DropOldNow()
    {
        int gone;
        lock (_gate)
        {
            var since = _time.GetUtcNow() - TimeSpan.FromDays(_days);
            gone = _keeps ? _entries.RemoveAll(e => e.At < since) : 0;
        }
        if (gone == 0) return;
        Rewrite();
        Changed?.Invoke();
    }

    private void AppendWaiting()
    {
        string lines;
        lock (_gate)
        {
            // As they are now: a line can have changed since it was put here.
            lines = string.Concat(_entries.Where(e => _waiting.Contains(e.Id)).Select(e => JsonSerializer.Serialize(e, Json) + "\n"));
            _waiting.Clear();
        }
        if (lines.Length == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path!))!);
        UserFile.Patiently(() =>
        {
            File.AppendAllText(_path!, lines);
            return true;
        });
    }

    private void Rewrite()
    {
        ActivityEntry[] all;
        lock (_gate)
        {
            if (!_keeps) return;
            all = [.. _entries];
            _waiting.Clear();
        }
        if (all.Length == 0)
        {
            Delete();
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path!))!);
        var lines = string.Concat(all.Select(e => JsonSerializer.Serialize(e, Json) + "\n"));
        UserFile.Patiently(() =>
        {
            File.WriteAllText(_path + ".tmp", lines);
            File.Move(_path + ".tmp", _path!, overwrite: true);
            return true;
        });
    }

    private void Delete()
    {
        if (_path is null) return;
        UserFile.Patiently(() =>
        {
            File.Delete(_path);
            File.Delete(_path + ".tmp");
            return true;
        });
    }
}
