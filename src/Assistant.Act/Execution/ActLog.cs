using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Act.Execution;

/// <summary>
/// Appends one JSON line per action.result: {"time": "2026-12-10T10:38:12.345+05:30", "session":
/// "20261210-103801-4f2a", "result": {...}, "text_length": n or null, "notes": [...]} (time and
/// session: <see cref="LogSession"/>, added 10 Dec so runs can be told apart).
/// No words are written here: the say args that carry them (<see cref="WordArgs"/>: typed's text,
/// heard.type_that's heard) are left out of the line, and type_text logs its length only. Block 11
/// still gets the whole result. Logging never throws.
/// </summary>
public sealed class ActLog(string path)
{
    /// <summary>Say args that hold the user's words, never written to the log.</summary>
    public static IReadOnlyList<string> WordArgs { get; } = ["text", "heard"];

    /// <summary>The names of what was clicked, too: "say.args.name". The app turns it off, because a name can be a person's chat.</summary>
    public static bool KeepsNames { get; set; } = true;

    private readonly Lock _lock = new();

    public string Path { get; } = path;

    public void Write(ActionResult result, int? textLength, IReadOnlyList<string> notes)
    {
        try
        {
            var text = Line(result, textLength, notes, KeepsNames).ToJsonString(ContractJson.Options) + "\n";
            lock (_lock)
            {
                if (System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                File.AppendAllText(Path, text);
            }
        }
        catch (IOException)
        {
            // A full disk or a locked file must not stop the assistant.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>What is written about a result.</summary>
    public static JsonObject Line(ActionResult result, int? textLength, IReadOnlyList<string> notes, bool keepsNames) => new()
    {
        ["time"] = LogSession.Now(),
        ["session"] = LogSession.Id,
        ["result"] = WithoutWords(ContractJson.ToNode(result), keepsNames),
        ["text_length"] = textLength,
        ["notes"] = new JsonArray([.. notes.Select(n => (JsonNode?)JsonValue.Create(keepsNames ? n : WithoutQuotes(n)))]),
    };

    /// <summary>A note tells the title of a window, or the name of a control, in quotes.</summary>
    private static string WithoutQuotes(string note) => System.Text.RegularExpressions.Regex.Replace(note, "\"[^\"]*\"|“[^”]*”", "\"…\"");

    private static JsonNode WithoutWords(JsonNode result, bool keepsNames)
    {
        if (result["say"]?["args"] is JsonObject args)
        {
            foreach (var name in WordArgs) args.Remove(name);
            if (!keepsNames) args.Remove("name");
            // "The cursor is not in “Message Rahul Sharma”" (28 Dec 2026).
            if (!keepsNames && args["why"] is JsonValue v && v.TryGetValue<string>(out var why)) args["why"] = WithoutQuotes(why);
        }
        // "Click Rahul Sharma": the name of what was clicked is a word, too.
        if (!keepsNames) (result["target"] as JsonObject)?.Remove("name");
        return result;
    }

    /// <summary>The folder for all logs, when the program has one of its own (an installed copy of the app); null: see <see cref="DefaultPath"/>.</summary>
    public static string? Folder { get; set; }

    /// <summary>In <see cref="Folder"/>; else logs/act-log.jsonl in the repo (found by walking up to Assistant.slnx), else under the current folder.</summary>
    public static string DefaultPath()
    {
        if (Folder is { } own) return System.IO.Path.Combine(own, "act-log.jsonl");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "Assistant.slnx")))
            {
                return System.IO.Path.Combine(dir.FullName, "logs", "act-log.jsonl");
            }
        }
        return System.IO.Path.Combine(Environment.CurrentDirectory, "logs", "act-log.jsonl");
    }
}

/// <summary>
/// What ties log lines to a run (practice-run gap 10, 10 Dec 2026): the wall-clock time of each line
/// (local, ISO 8601 with the offset) and one id per run, shared by act-log.jsonl and
/// voice-log.jsonl. t_ms restarts with every run; these do not. A program that starts the voice engine again begins a new
/// run (23 Dec 2026): the engine's clock and its numbers start at the beginning too.
/// </summary>
public static class LogSession
{
    /// <summary>This run's id: its start time and 4 random hex digits ("20261210-103801-4f2a").</summary>
    public static string Id { get; private set; } = NewId();

    /// <summary>A new run starts now: a new id for everything written from here on.</summary>
    public static void Begin() => Id = NewId();

    private static string NewId() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Random.Shared.Next(0x10000):x4}");

    /// <summary>Now, as written in the logs: "2026-12-10T10:38:12.345+05:30".</summary>
    public static string Now() => Format(DateTimeOffset.Now);

    public static string Format(DateTimeOffset time) =>
        time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The last results that carry an undo step, oldest first. Recorded only: nothing undoes yet.</summary>
public sealed class UndoJournal(int capacity)
{
    private readonly Lock _lock = new();
    private readonly Queue<ActionResult> _items = new();

    public int Capacity { get; } = Math.Max(1, capacity);

    public IReadOnlyList<ActionResult> Items
    {
        get { lock (_lock) return [.. _items]; }
    }

    public void Add(ActionResult result)
    {
        if (result.Undo is null) return;
        lock (_lock)
        {
            _items.Enqueue(result);
            while (_items.Count > Capacity) _items.Dequeue();
        }
    }
}
