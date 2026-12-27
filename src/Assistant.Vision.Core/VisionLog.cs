using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// The vision lane's log (18 Dec 2026), demo/output/vision/&lt;session&gt;.jsonl: one contract message per line
/// (vision.session, vision.stats, vision.gesture, vision.deixis, and the intents and action.results whose source is
/// speech+pointer or vision.gesture). Numbers, names of controls and gesture ids only: never a camera image, a face
/// image or a face embedding. *.jsonl is git-ignored. Written only with --gesture.
/// </summary>
/// <param name="path">Empty: nothing is written.</param>
public sealed class VisionLog(string path, string session) : IDisposable
{
    private readonly Lock _gate = new();
    private StreamWriter? _writer;
    private bool _disposed;

    public string Path { get; } = path;

    /// <summary>The run id every log of this run shares.</summary>
    public string Session { get; } = session;

    /// <summary>demo/output/vision/&lt;session&gt;.jsonl under <paramref name="root"/> (the repo's top).</summary>
    public static string DefaultPath(string root, string session) =>
        System.IO.Path.Combine(root, "demo", "output", "vision", session + ".jsonl");

    /// <summary>How many lines were written (for tests and :vision).</summary>
    public int Lines { get; private set; }

    /// <param name="more">Numbers for whoever reads the log, next to what the contract has.</param>
    public void Write(IContractMessage message, JsonObject? more = null)
    {
        if (Path.Length == 0) return;
        var line = more is not null ? With(ContractJson.ToNode(message), more).ToJsonString(ContractJson.Options) : WithoutNames ? Nameless(ContractJson.ToNode(message)).ToJsonString(ContractJson.Options) : ContractJson.Serialize(message);
        lock (_gate)
        {
            if (_disposed) return;
            if (_writer is null)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                _writer = new StreamWriter(Path, append: true) { AutoFlush = true };
            }
            _writer.WriteLine(line);
            Lines++;
        }
    }

    /// <summary>The app: no names of buttons, chats or people in it. The console's log has them, for whoever develops the gestures.</summary>
    public bool WithoutNames { get; init; }

    private JsonNode With(JsonNode node, JsonObject more)
    {
        if (WithoutNames) Nameless(node);
        foreach (var (name, value) in more) node[name] = value?.DeepClone();
        return node;
    }

    private static JsonNode Nameless(JsonNode node)
    {
        switch (node)
        {
            case JsonObject all:
                foreach (var (name, value) in all.ToList())
                {
                    if (name is "name" or "choice_name" or "text" && value is JsonValue) all[name] = "";
                    else if (value is not null) Nameless(value);
                }
                break;
            case JsonArray list:
                foreach (var each in list) if (each is not null) Nameless(each);
                break;
        }
        return node;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }

    /// <summary>The settings in force as the log writes them: snake_case names, numbers and names only.</summary>
    public static JsonObject Settings(GestureConfig config) =>
        JsonSerializer.SerializeToNode(config, SettingsJson)!.AsObject();

    private static readonly JsonSerializerOptions SettingsJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
}
