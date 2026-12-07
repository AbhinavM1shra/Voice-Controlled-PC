using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Act.Execution;

/// <summary>
/// Appends one JSON line per action.result: {"result": {...}, "text_length": n or null, "notes": [...]}.
/// No words are written here: the say args that carry them (<see cref="WordArgs"/>: typed's text,
/// heard.type_that's heard) are left out of the line, and type_text logs its length only. Block 11
/// still gets the whole result. Logging never throws.
/// </summary>
public sealed class ActLog(string path)
{
    /// <summary>Say args that hold the user's words, never written to the log.</summary>
    public static IReadOnlyList<string> WordArgs { get; } = ["text", "heard"];

    private readonly Lock _lock = new();

    public string Path { get; } = path;

    public void Write(ActionResult result, int? textLength, IReadOnlyList<string> notes)
    {
        try
        {
            var line = new JsonObject
            {
                ["result"] = WithoutWords(ContractJson.ToNode(result)),
                ["text_length"] = textLength,
                ["notes"] = new JsonArray([.. notes.Select(n => (JsonNode?)JsonValue.Create(n))]),
            };
            var text = line.ToJsonString(ContractJson.Options) + "\n";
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

    private static JsonNode WithoutWords(JsonNode result)
    {
        if (result["say"]?["args"] is JsonObject args)
        {
            foreach (var name in WordArgs) args.Remove(name);
        }
        return result;
    }

    /// <summary>demo/output/act-log.jsonl in the repo (found by walking up to Assistant.slnx), else under the current folder.</summary>
    public static string DefaultPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "Assistant.slnx")))
            {
                return System.IO.Path.Combine(dir.FullName, "demo", "output", "act-log.jsonl");
            }
        }
        return System.IO.Path.Combine(Environment.CurrentDirectory, "demo", "output", "act-log.jsonl");
    }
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
