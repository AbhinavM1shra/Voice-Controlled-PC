using System.Globalization;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Config;

/// <summary>What a pattern slot stands for.</summary>
public enum SlotKind
{
    /// <summary>&lt;control&gt;: words fuzzy-matched against screen.controls[].name.</summary>
    Control,
    /// <summary>&lt;this&gt;: a deictic word meaning the focused window.</summary>
    This,
    /// <summary>&lt;app&gt;: words passed through as args.app.</summary>
    App,
    /// <summary>&lt;window&gt;: words of the title of a window that is open, or of a tab of the one in front (28 Dec 2026; <see cref="Commands.WindowTitles"/>).</summary>
    Window,
    /// <summary>&lt;number&gt;: digits or number words, passed as args.amount.</summary>
    Number,
    /// <summary>&lt;keys&gt;: key names ("control s"), passed as args.keys (2026-12-09, review issue 5; <see cref="Commands.KeyNames"/>).</summary>
    Keys,
}

/// <summary>What a slot-less command acts on.</summary>
public enum CommandTarget { None, FocusedField, FocusedWindow }

/// <summary>
/// Where an inline pattern (commands.yaml <c>inline</c>) may stand inside a dictation: anywhere, or only
/// at the start / end of the utterance (or right next to another inline command).
/// </summary>
public enum InlineAt { Anywhere, Start, End }

/// <summary>The router's own mode. Commands are only live in one of them.</summary>
public enum RouterMode { Normal, Sleep, Spelling }

/// <param name="Text">The pattern as written, e.g. "click &lt;control&gt;". Reported as args.matched_phrase.</param>
/// <param name="Prefix">Literal words before the slot (all of them, if there is no slot).</param>
/// <param name="Suffix">Literal words after the slot.</param>
public sealed record CommandPattern(string Text, IReadOnlyList<string> Prefix, SlotKind? Slot, IReadOnlyList<string> Suffix)
{
    public int LiteralCount => Prefix.Count + Suffix.Count;

    public static CommandPattern Parse(string text)
    {
        var prefix = new List<string>();
        var suffix = new List<string>();
        SlotKind? slot = null;
        foreach (var raw in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.StartsWith('<'))
            {
                if (slot is not null) throw new InvalidDataException($"Pattern '{text}' has more than one slot.");
                slot = raw switch
                {
                    "<control>" => SlotKind.Control,
                    "<this>" => SlotKind.This,
                    "<app>" => SlotKind.App,
                    "<window>" => SlotKind.Window,
                    "<number>" => SlotKind.Number,
                    "<keys>" => SlotKind.Keys,
                    _ => throw new InvalidDataException($"Pattern '{text}' has an unknown slot {raw}."),
                };
                continue;
            }
            (slot is null ? prefix : suffix).AddRange(TextNorm.Parts(raw));
        }
        // A bare <number> ("three") is the one pattern with no words: a command-mode-only short form.
        if (prefix.Count + suffix.Count == 0 && slot != SlotKind.Number) throw new InvalidDataException($"Pattern '{text}' has no words.");
        return new CommandPattern(text, prefix, slot, suffix);
    }
}

/// <param name="ValidStates">List states where the command is valid; null means any.</param>
public sealed record CommandDef(
    string Id,
    IReadOnlyList<CommandPattern> Patterns,
    IntentAction Action,
    IReadOnlySet<ListState>? ValidStates,
    CommandTarget Target,
    RouterMode OnlyIn,
    JsonObject Args)
{
    public bool IsValidIn(ListState state) => ValidStates is null || ValidStates.Contains(state);

    /// <summary>
    /// A single generic word people also dictate ("back", "click", "louder", a bare number): a
    /// command only in command mode, and only said on its own. While dictating it is text.
    /// </summary>
    public bool CommandModeOnly { get; init; }

    /// <summary>
    /// 28 Dec 2026 (commands.yaml <c>hidden</c>): what the recogniser often makes of a command ("two numbers"), or another
    /// way to say one. Understood, but not shown in the help, not a hotword, and matched only word for word.
    /// </summary>
    public bool Hidden { get; init; }

    /// <summary>
    /// The patterns that run as a command wherever they are said inside a dictation, with no pause
    /// around them (commands.yaml <c>inline</c>; 13 Dec 2026). "type" / "literal" right before one types it.
    /// </summary>
    public IReadOnlyList<CommandPattern> InlinePatterns { get; init; } = [];

    /// <summary>Where <see cref="InlinePatterns"/> may stand (commands.yaml <c>inline_at</c>).</summary>
    public InlineAt InlineAt { get; init; }

    /// <summary>The action this would be in contract v2 (action: none in v1): Block 6 gives kind none, reason needs_v2_action.</summary>
    public string? V2Action => Action == IntentAction.None ? Args["v2_action"]?.GetValue<string>() : null;

    /// <summary>
    /// One of <see cref="RecoveryCommands.All"/> (args.recovery): Part 2 handles the phrase itself
    /// instead of sending the action as is.
    /// </summary>
    public string? Recovery => Args["recovery"]?.GetValue<string>();
}

/// <summary>The recovery commands' args.recovery values (data/commands.yaml).</summary>
public static class RecoveryCommands
{
    /// <summary>"type that": type the last words heard, cleaned as Block 7 would.</summary>
    public const string TypeThat = "type_that";

    /// <summary>"make that a command": delete the last dictation, then run its words as a command.</summary>
    public const string MakeThatACommand = "make_that_a_command";

    /// <summary>"scratch that": delete the last dictation, nothing more.</summary>
    public const string ScratchThat = "scratch_that";

    /// <summary>"type that again": the last dictation, as it was typed (20 Dec 2026).</summary>
    public const string TypeAgain = "type_again";

    public static IReadOnlyList<string> All { get; } = [TypeThat, MakeThatACommand, ScratchThat, TypeAgain];
}

/// <summary>data/commands.yaml, validated.</summary>
public sealed class CommandCatalog
{
    private CommandCatalog(IReadOnlyList<CommandDef> commands) => Commands = commands;

    public IReadOnlyList<CommandDef> Commands { get; }

    public IEnumerable<CommandDef> LiveIn(RouterMode mode) => Commands.Where(c => c.OnlyIn == mode);

    public CommandDef this[string id] => Commands.Single(c => c.Id == id);

    /// <summary>The same commands without some, for a part the user has turned off.</summary>
    public CommandCatalog Without(Func<CommandDef, bool> left) => new([.. Commands.Where(c => !left(c))]);

    public static CommandCatalog Parse(string yaml)
    {
        var dtos = ConfigLoader.Yaml.Deserialize<List<CommandYaml>>(yaml) ?? [];
        var commands = dtos.Select(ToDef).ToList();

        var duplicateIds = commands.GroupBy(c => c.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicateIds.Count > 0) throw new InvalidDataException($"Duplicate command ids: {string.Join(", ", duplicateIds)}");

        var duplicatePatterns = commands
            .SelectMany(c => c.Patterns.Select(p => (c.OnlyIn, p.Text)))
            .GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key.Text).ToList();
        if (duplicatePatterns.Count > 0) throw new InvalidDataException($"Patterns used twice: {string.Join(", ", duplicatePatterns)}");

        return new CommandCatalog(commands);
    }

    private static CommandDef ToDef(CommandYaml dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Id)) throw new InvalidDataException("A command has no id.");
        var where = $"command '{dto.Id}'";
        if (dto.Patterns.Count == 0) throw new InvalidDataException($"{where} has no patterns.");
        if (dto.ValidStates is not { Count: > 0 }) throw new InvalidDataException($"{where} has no valid_states.");

        IReadOnlySet<ListState>? states = dto.ValidStates.Contains("any")
            ? null
            : dto.ValidStates.Select(s => Parse<ListState>(s, where)).ToHashSet();

        var def = new CommandDef(
            dto.Id,
            dto.Patterns.Select(CommandPattern.Parse).ToList(),
            Parse<IntentAction>(dto.Action, where),
            states,
            dto.Target is null ? CommandTarget.None : Parse<CommandTarget>(dto.Target, where),
            dto.OnlyIn is null ? RouterMode.Normal : Parse<RouterMode>(dto.OnlyIn, where),
            ToJson(dto.Args, where))
        {
            CommandModeOnly = dto.CommandModeOnly,
            Hidden = dto.Hidden,
            InlineAt = dto.InlineAt is null ? InlineAt.Anywhere : Parse<InlineAt>(dto.InlineAt, where),
        };
        if (dto.Inline is { Count: > 0 })
        {
            var unknown = dto.Inline.Where(i => def.Patterns.All(p => p.Text != i)).ToList();
            if (unknown.Count > 0) throw new InvalidDataException($"{where}: inline patterns not in patterns: {string.Join(", ", unknown)}");
            def = def with { InlinePatterns = def.Patterns.Where(p => dto.Inline.Contains(p.Text)).ToList() };
            if (def.InlinePatterns.Any(p => p.Slot is not null))
                throw new InvalidDataException($"{where}: an inline pattern cannot have a slot.");
        }
        if (def.Action == IntentAction.None && def.V2Action is null)
            throw new InvalidDataException($"{where}: action none needs args.v2_action (the action it would be in contract v2).");
        if (def.Patterns.Any(p => p.LiteralCount == 0) && !def.CommandModeOnly)
            throw new InvalidDataException($"{where}: a pattern with no words (a bare <number>) must be command_mode_only.");
        if (def.Recovery is { } recovery && !RecoveryCommands.All.Contains(recovery))
            throw new InvalidDataException($"{where}: args.recovery '{recovery}' is not one of {string.Join(", ", RecoveryCommands.All)}.");
        return def;
    }

    // snake_case data value -> PascalCase enum member ("list_start" -> ListStart).
    private static T Parse<T>(string text, string where) where T : struct, Enum
    {
        var pascal = string.Concat(text.Split('_').Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
        return Enum.TryParse<T>(pascal, ignoreCase: false, out var value)
            ? value
            : throw new InvalidDataException($"{where}: '{text}' is not a valid {typeof(T).Name}.");
    }

    private static JsonObject ToJson(Dictionary<string, string>? args, string where)
    {
        var json = new JsonObject();
        foreach (var (key, value) in args ?? [])
        {
            if (key == "keys")
            {
                // press_keys: "alt+right", as the contract's list of key names.
                var keys = value.Split('+');
                if (keys.FirstOrDefault(k => !KeyWireNames.IsKnown(k)) is { } unknown) throw new InvalidDataException($"{where}: args.keys: '{unknown}' is not a key name.");
                json[key] = new JsonArray([.. keys.Select(k => (JsonNode)k)]);
                continue;
            }
            json[key] = value switch
            {
                "true" => JsonValue.Create(true),
                "false" => JsonValue.Create(false),
                // A fixed key chord ("ctrl+t"): the same key list a spoken "press control t" gives.
                _ when key == "keys" => new JsonArray([.. value.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => (JsonNode)JsonValue.Create(k))]),
                _ when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => JsonValue.Create(n),
                _ => JsonValue.Create(value),
            };
        }
        return json;
    }
}

public sealed class CommandYaml
{
    public string Id { get; set; } = "";
    public List<string> Patterns { get; set; } = [];
    public string Action { get; set; } = "";
    public List<string>? ValidStates { get; set; }
    public string? Target { get; set; }
    public string? OnlyIn { get; set; }
    public Dictionary<string, string>? Args { get; set; }
    public bool CommandModeOnly { get; set; }
    public bool Hidden { get; set; }
    public List<string>? Inline { get; set; }
    public string? InlineAt { get; set; }
}
