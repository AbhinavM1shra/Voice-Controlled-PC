using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Vision;

/// <summary>The vision lane's own voice commands (Step 1). With --gesture only; without it they get "Gestures are off".</summary>
public enum VisionCommand
{
    CameraOn,
    CameraOff,
    /// <summary>Gestures on (the pointer keeps working either way).</summary>
    GesturesOn,
    GesturesOff,
    PointerOn,
    PointerOff,
    /// <summary>The current head pose becomes the new neutral.</summary>
    Recenter,
    Calibrate,
    DwellOn,
    DwellOff,
}

/// <summary>
/// data/gestures.yaml (vision lane, 18 Dec 2026): the phrases of the vision voice commands. Read even
/// without --gesture, only so that "camera on" said then gets "Gestures are off. Start with --gesture."
/// instead of going to Part 2. Loading it starts nothing.
/// </summary>
public sealed class VisionPhrases
{
    private readonly Dictionary<string, VisionCommand> _commands;

    private readonly Dictionary<string, VisionCommand> _near;

    private VisionPhrases(Dictionary<string, VisionCommand> commands, Dictionary<string, VisionCommand> near) => (_commands, _near) = (commands, near);

    /// <summary>What the speech model makes of some of them when it mishears them, normalised. Only for turning something off.</summary>
    public IReadOnlyDictionary<string, VisionCommand> NearMatches => _near;

    /// <summary>
    /// The command that these words, said alone, probably are: "pointer of". The caller must know that no command matches them, and that the thing is on.
    /// </summary>
    public VisionCommand? MatchNear(string heard) => _near.TryGetValue(Normalize(heard), out var command) ? command : null;

    /// <summary>The commands that a near match may stand for: they only turn something off.</summary>
    public static IReadOnlyList<VisionCommand> TurnOff { get; } = [VisionCommand.PointerOff, VisionCommand.CameraOff, VisionCommand.GesturesOff, VisionCommand.DwellOff];

    /// <summary>Every phrase, normalised (<see cref="Normalize"/>), with its command.</summary>
    public IReadOnlyDictionary<string, VisionCommand> Commands => _commands;

    /// <summary>The command these words are, said alone; null for anything else.</summary>
    public VisionCommand? Match(string heard) =>
        _commands.TryGetValue(Normalize(heard), out var command) ? command : null;

    /// <summary>data/gestures.yaml next to the app.</summary>
    public static VisionPhrases Load(string? path = null) =>
        Parse(File.ReadAllText(path ?? DefaultPath()));

    public static string DefaultPath() => Path.Combine(AppContext.BaseDirectory, "data", "gestures.yaml");

    public static VisionPhrases Parse(string yaml)
    {
        GesturesYaml dto;
        try
        {
            dto = Yaml.Deserialize<GesturesYaml>(yaml) ?? new GesturesYaml();
        }
        catch (YamlException e)
        {
            throw new InvalidDataException($"gestures.yaml: {e.InnerException?.Message ?? e.Message}", e);
        }
        var commands = new Dictionary<string, VisionCommand>(StringComparer.Ordinal);
        foreach (var (id, phrases) in dto.VoiceCommands)
        {
            var command = CommandOf(id);
            foreach (var phrase in phrases)
            {
                var key = Normalize(phrase);
                if (key.Length == 0) throw new InvalidDataException($"gestures.yaml voice_commands.{id}: an empty phrase.");
                if (!commands.TryAdd(key, command)) throw new InvalidDataException($"gestures.yaml voice_commands: \"{phrase}\" is given twice.");
            }
        }
        foreach (var missing in Enum.GetValues<VisionCommand>().Where(c => !commands.ContainsValue(c)))
            throw new InvalidDataException($"gestures.yaml voice_commands: no phrase for {Wire(missing)}.");
        var near = new Dictionary<string, VisionCommand>(StringComparer.Ordinal);
        foreach (var (id, phrases) in dto.NearMatches)
        {
            var command = CommandOf(id, "near_matches");
            if (!TurnOff.Contains(command)) throw new InvalidDataException($"gestures.yaml near_matches.{id}: only what turns something off may be heard in words that are nearly right.");
            foreach (var phrase in phrases)
            {
                var key = Normalize(phrase);
                if (key.Length == 0) throw new InvalidDataException($"gestures.yaml near_matches.{id}: an empty phrase.");
                if (commands.ContainsKey(key) || !near.TryAdd(key, command)) throw new InvalidDataException($"gestures.yaml near_matches: \"{phrase}\" is given twice.");
            }
        }
        return new VisionPhrases(commands, near);
    }

    /// <summary>The command's id in gestures.yaml and the logs: camera_on, gestures_off, ...</summary>
    public static string Wire(VisionCommand command)
    {
        var name = command.ToString();
        var text = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i])) text.Append('_');
            text.Append(char.ToLowerInvariant(name[i]));
        }
        return text.ToString();
    }

    private static VisionCommand CommandOf(string id, string section = "voice_commands") =>
        Enum.GetValues<VisionCommand>().FirstOrDefault(c => Wire(c) == id) is var c && Wire(c) == id
            ? c
            : throw new InvalidDataException($"gestures.yaml {section}: '{id}' is not one of {string.Join(", ", Enum.GetValues<VisionCommand>().Select(Wire))}.");

    /// <summary>
    /// Lower case, letters, digits and apostrophes only, single spaces, a leading or trailing "please" dropped:
    /// "Camera on." and "please camera on" are "camera on"; "re-center" is "re center".
    /// </summary>
    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch == '\'') builder.Append(ch);
            else if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
        }
        var words = builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && words[0] == "please") words.RemoveAt(0);
        if (words.Count > 1 && words[^1] == "please") words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    internal static IDeserializer Yaml { get; } = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();
}

/// <summary>data/gestures.yaml's shape (for the deserializer only).</summary>
public sealed class GesturesYaml
{
    /// <summary>Command id (camera_on ...) to the phrases that say it.</summary>
    public Dictionary<string, List<string>> VoiceCommands { get; set; } = [];

    /// <summary>What is heard instead of them, for the ones that turn something off (fixes 1).</summary>
    public Dictionary<string, List<string>> NearMatches { get; set; } = [];

    /// <summary>"click this", "scroll here" (Step 2): read by <see cref="DeixisGrammar"/>.</summary>
    public DeixisYaml? Deixis { get; set; }

    /// <summary>Face gestures (Step 5): read by <see cref="FaceGestureSet"/>.</summary>
    public Dictionary<string, FaceGestureYaml>? FaceGestures { get; set; }
}

/// <summary>One face gesture in data/gestures.yaml (for the deserializer only).</summary>
public sealed class FaceGestureYaml
{
    public List<string> Signal { get; set; } = [];
    public double Neutral { get; set; }
    public double Max { get; set; }
    public string Action { get; set; } = "";
    public string Label { get; set; } = "";
    public string Prompt { get; set; } = "";
}
