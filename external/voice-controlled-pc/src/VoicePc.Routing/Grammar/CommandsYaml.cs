using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace VoicePc.Routing.Grammar;

/// <summary>
/// The command grammar, read from a <c>commands.yaml</c> (decision 4, issue 7 on 9 Dec 2026): the one
/// grammar Part 2 (the Voice-Controlled-PC repo's <c>data/commands.yaml</c>) matches with, so the
/// router, the hotwords and "what can I say" here never drift from it. There is no built-in list any
/// more; the file is required.
/// <para>
/// Each command becomes one <see cref="PhraseEntry"/> with the command's id. Its patterns become
/// templates: <c>&lt;control&gt;</c> → <c>{element}</c>, <c>&lt;app&gt;</c> → <c>{app}</c>,
/// <c>&lt;number&gt;</c> → <c>{number}</c>, <c>&lt;keys&gt;</c> → <c>{keys}</c>, <c>&lt;this&gt;</c>
/// → <c>(this|that|it)</c>. Its target here:
/// </para>
/// <list type="bullet">
/// <item>Control (the mode manager): <c>stop</c>; <c>pause_listening</c> (sleep); <c>set_mode</c> with
/// <c>mode</c> command, dictation, default, spelling, or listening in sleep (wake up).</item>
/// <item>Dictation (the dictation engine, Layer 8): new_line, new_paragraph, the list actions, format,
/// restore, show_changes, and the recovery commands (<c>args.recovery</c>).</item>
/// <item>Command (Layer 5): everything else.</item>
/// </list>
/// <para>
/// Modes: <c>only_in: sleep</c> → Sleep; <c>only_in: spelling</c> → Spelling; <c>command_mode_only</c>
/// → Command; control phrases → every awake mode; the rest → Command and Dictation. Spelling is shelved
/// (7 Dec): unless <c>spelling</c> is true, the commands that enter it and those only live in it are
/// left out.
/// </para>
/// </summary>
public static partial class CommandsYaml
{
    /// <summary>$VOICEPC_COMMANDS: the file to load when no path is given.</summary>
    public const string EnvironmentVariable = "VOICEPC_COMMANDS";

    /// <summary>Where the file is found when searching upwards: data/commands.yaml.</summary>
    public static readonly string RelativePath = Path.Combine("data", "commands.yaml");

    /// <summary>"what can I say": the bar shows its help panel for this command.</summary>
    public const string HelpId = CommandIds.WhatCanISay;

    private static readonly IReadOnlySet<RecognitionMode> CommandAndDictation = new HashSet<RecognitionMode> { RecognitionMode.Command, RecognitionMode.Dictation };
    private static readonly IReadOnlySet<RecognitionMode> CommandOnly = new HashSet<RecognitionMode> { RecognitionMode.Command };
    private static readonly IReadOnlySet<RecognitionMode> SleepOnly = new HashSet<RecognitionMode> { RecognitionMode.Sleep };
    private static readonly IReadOnlySet<RecognitionMode> SpellingOnly = new HashSet<RecognitionMode> { RecognitionMode.Spelling };
    private static readonly IReadOnlySet<RecognitionMode> Awake = new HashSet<RecognitionMode>
        { RecognitionMode.Command, RecognitionMode.Dictation, RecognitionMode.Spelling };

    private static readonly HashSet<string> DictationActions = new(StringComparer.Ordinal)
        { "new_line", "new_paragraph", "list_start", "list_next", "list_end", "indent", "outdent", "format", "restore", "show_changes" };

    /// <summary>The grammar from a file.</summary>
    public static PhraseGrammar CreateGrammar(string path, SlotTypes? slots = null, bool spelling = false) =>
        new(Load(path, spelling), slots);

    /// <summary>The entries in a file.</summary>
    /// <exception cref="FileNotFoundException">No such file.</exception>
    /// <exception cref="InvalidDataException">The file is not a valid commands.yaml (the message names the command).</exception>
    public static IReadOnlyList<PhraseEntry> Load(string path, bool spelling = false)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No command grammar at {path}.", path);
        }
        return Parse(File.ReadAllText(path), path, spelling);
    }

    /// <summary>The entries in commands.yaml text; <paramref name="source"/> names it in errors.</summary>
    public static IReadOnlyList<PhraseEntry> Parse(string yaml, string source = "commands.yaml", bool spelling = false)
    {
        List<CommandYaml>? commands;
        try
        {
            commands = new DeserializerBuilder()
                .WithNamingConvention(UnderscoredNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build()
                .Deserialize<List<CommandYaml>>(yaml);
        }
        catch (YamlException e)
        {
            throw new InvalidDataException($"{source}: not valid YAML at line {e.Start.Line}: {e.Message}", e);
        }
        if (commands is null || commands.Count == 0)
        {
            throw new InvalidDataException($"{source}: no commands.");
        }
        var entries = new List<PhraseEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in commands)
        {
            if (string.IsNullOrWhiteSpace(c.Id))
            {
                throw new InvalidDataException($"{source}: a command has no id.");
            }
            if (!ids.Add(c.Id))
            {
                throw new InvalidDataException($"{source}: command id \"{c.Id}\" appears twice.");
            }
            if (c.Patterns.Count == 0)
            {
                throw new InvalidDataException($"{source}: command \"{c.Id}\" has no patterns.");
            }
            if (string.IsNullOrWhiteSpace(c.Action))
            {
                throw new InvalidDataException($"{source}: command \"{c.Id}\" has no action.");
            }
            if (ToEntry(c, source, spelling) is { } entry)
            {
                entries.Add(entry);
            }
        }
        return entries;
    }

    /// <summary>
    /// The file to load: <paramref name="explicitPath"/> (a command-line option), then
    /// $VOICEPC_COMMANDS, then data/commands.yaml in the app's folder, the current folder or any folder
    /// above them (so inside a Voice-Controlled-PC checkout, where this repo is
    /// external/voice-controlled-pc, Part 2's own file is found).
    /// </summary>
    /// <exception cref="FileNotFoundException">None of them exists; the message says how to give one.</exception>
    public static string Find(string? explicitPath = null, IEnumerable<string>? searchFrom = null)
    {
        if (explicitPath is not null)
        {
            return File.Exists(explicitPath)
                ? Path.GetFullPath(explicitPath)
                : throw new FileNotFoundException($"No command grammar at {explicitPath} (--commands).", explicitPath);
        }
        string? fromEnv = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return File.Exists(fromEnv)
                ? Path.GetFullPath(fromEnv)
                : throw new FileNotFoundException($"No command grammar at {fromEnv} (${EnvironmentVariable}).", fromEnv);
        }
        foreach (string start in searchFrom ?? [AppContext.BaseDirectory, Directory.GetCurrentDirectory()])
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, RelativePath);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        throw new FileNotFoundException(
            $"No command grammar: pass --commands <file>, set ${EnvironmentVariable}, or run inside a Voice-Controlled-PC " +
            $"checkout (its {RelativePath.Replace('\\', '/')} is found by searching upwards).");
    }

    private static PhraseEntry? ToEntry(CommandYaml c, string source, bool spelling)
    {
        string only = (c.OnlyIn ?? "normal").ToLowerInvariant();
        string? mode = c.Args.TryGetValue("mode", out var m) ? Scalar(m) : null;
        if (!spelling && (only == "spelling" || c.Action == "set_mode" && mode == "spelling"))
        {
            return null; // shelved
        }
        PhraseTarget target;
        ControlAction? control = null;
        switch (c.Action)
        {
            case "stop":
                (target, control) = (PhraseTarget.Control, ControlAction.Stop);
                break;
            case "pause_listening":
                (target, control) = (PhraseTarget.Control, ControlAction.Sleep);
                break;
            case "set_mode" when mode is "command":
                (target, control) = (PhraseTarget.Control, ControlAction.CommandMode);
                break;
            case "set_mode" when mode is "dictation":
                (target, control) = (PhraseTarget.Control, ControlAction.DictationMode);
                break;
            case "set_mode" when mode is "default":
                (target, control) = (PhraseTarget.Control, ControlAction.AutoMode);
                break;
            case "set_mode" when mode is "spelling":
                (target, control) = (PhraseTarget.Control, ControlAction.SpellingMode);
                break;
            case "set_mode" when mode is "listening" && only == "sleep":
                (target, control) = (PhraseTarget.Control, ControlAction.Wake);
                break;
            case "set_mode" when mode is "listening" && only == "spelling":
                target = PhraseTarget.Dictation; // "done": ends spelling
                break;
            default:
                target = DictationActions.Contains(c.Action!) || c.Args.ContainsKey("recovery") ? PhraseTarget.Dictation : PhraseTarget.Command;
                break;
        }
        var modes = only switch
        {
            "sleep" => SleepOnly,
            "spelling" => SpellingOnly,
            "normal" when c.CommandModeOnly => CommandOnly,
            "normal" when target == PhraseTarget.Control => control == ControlAction.Stop ? CommandAndDictation : Awake,
            "normal" => CommandAndDictation,
            _ => throw new InvalidDataException($"{source}: command \"{c.Id}\": only_in must be normal, sleep or spelling."),
        };
        var phrases = new List<string>();
        foreach (string pattern in c.Patterns)
        {
            string template = Slot().Replace(pattern.Trim().ToLowerInvariant(), s => s.Groups[1].Value switch
            {
                "control" => "{element}",
                "app" => "{app}",
                "number" => "{number}",
                "keys" => "{keys}",
                "this" => "(this|that|it)",
                var other => throw new InvalidDataException($"{source}: command \"{c.Id}\": unknown slot <{other}> in \"{pattern}\"."),
            });
            try
            {
                _ = new PhraseTemplate(template);
            }
            catch (FormatException e)
            {
                throw new InvalidDataException($"{source}: command \"{c.Id}\": pattern \"{pattern}\": {e.Message}", e);
            }
            phrases.Add(template);
        }
        return new PhraseEntry
        {
            Id = c.Id!,
            Target = target,
            Action = control,
            Modes = modes,
            Phrases = phrases,
            CommandAction = c.Action!,
            Args = c.Args.ToDictionary(kv => kv.Key, kv => Scalar(kv.Value) ?? "", StringComparer.Ordinal),
        };
    }

    private static string? Scalar(object? value) => value switch
    {
        null => null,
        string s => s,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    [GeneratedRegex("<([a-z_]+)>")]
    private static partial Regex Slot();

    /// <summary>One command as commands.yaml writes it; fields this repo does not use are ignored.</summary>
    private sealed class CommandYaml
    {
        public string? Id { get; set; }
        public List<string> Patterns { get; set; } = [];
        public string? Action { get; set; }
        public string? OnlyIn { get; set; }
        public bool CommandModeOnly { get; set; }
        public Dictionary<string, object?> Args { get; set; } = [];
    }
}
