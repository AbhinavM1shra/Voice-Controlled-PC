using Assistant.Contracts;
using Assistant.Understand.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Understand.Config;

/// <summary>Reads data/understand.yaml. Unknown keys and missing values are errors.</summary>
public static class ConfigLoader
{
    internal static IDeserializer Yaml { get; } = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    /// <param name="runtimeOverride">slm.runtime to use instead of the file's (ASSISTANT_SLM_RUNTIME, 10 Dec); null or empty: the file's.</param>
    public static UnderstandConfig Parse(string yaml, string? runtimeOverride = null)
    {
        var dto = Yaml.Deserialize<UnderstandYaml>(yaml) ?? throw new InvalidDataException("understand.yaml is empty.");
        var t = dto.Thresholds;
        var thresholds = new Thresholds(
            Unit(t.Confident, "thresholds.confident"),
            Unit(t.ControlAccept, "thresholds.control_accept"),
            Unit(t.ClarifyWithin, "thresholds.clarify_within"),
            Unit(t.ClarifyFloor, "thresholds.clarify_floor"),
            Unit(t.PartialNameFactor, "thresholds.partial_name_factor"),
            Unit(t.SelfCorrectionMinConf, "thresholds.self_correction_min_conf"),
            Unit(t.PhoneticScore, "thresholds.phonetic_score"),
            t.NoiseDictationBelow is null ? 0.30 : Unit(t.NoiseDictationBelow, "thresholds.noise_dictation_below"),
            t.NoiseDictationMaxWords is null ? 2 : t.NoiseDictationMaxWords.Value >= 0 ? t.NoiseDictationMaxWords.Value
                : throw new InvalidDataException("thresholds.noise_dictation_max_words must be 0 or more (0: never drop)."));

        var escapeWords = Words(dto.EscapeWords, "escape_words");
        var forceCommandWords = Words(dto.ForceCommandWords, "force_command_words");
        if (escapeWords.Overlaps(forceCommandWords)) throw new InvalidDataException("escape_words and force_command_words overlap.");
        foreach (var name in dto.Capitalize.Classes.Where(c => !dto.SelfCorrection.ClosedClasses.ContainsKey(c)))
            throw new InvalidDataException($"capitalize.classes: '{name}' is not in self_correction.closed_classes.");

        return new UnderstandConfig
        {
            Thresholds = thresholds,
            EscapeWords = escapeWords,
            ForceCommandWords = forceCommandWords,
            CommandPauseMs = Positive(dto.Pauses.CommandPauseMs, "pauses.command_pause_ms"),
            ChainConnectors = Words(dto.Chain.Connectors, "chain.connectors"),
            MaxChainedCommands = Positive(dto.Chain.MaxCommands, "chain.max_commands"),
            PoliteWords = Words(dto.PoliteWords, "polite_words"),
            AppSuffixPrepositions = Words(dto.FocusedAppSuffix.Prepositions, "focused_app_suffix.prepositions"),
            AppSuffixArticles = Words(dto.FocusedAppSuffix.Articles, "focused_app_suffix.articles"),
            DeicticWords = Words(dto.DeicticWords, "deictic_words"),
            KnownApps = Words(dto.KnownApps, "known_apps")
                .Concat(dto.DictationStyle.Clean.Apps.Concat(dto.DictationStyle.Verbatim.Apps).Select(TextNorm.Simplify))
                .ToHashSet(StringComparer.Ordinal),
            AppAliases = dto.AppAliases.Where(a => TextNorm.Simplify(a.Key).Length > 0 && !string.IsNullOrWhiteSpace(a.Value))
                .ToDictionary(a => TextNorm.Simplify(a.Key), a => a.Value.Trim(), StringComparer.Ordinal),
            RiskWords = Words(dto.RiskWords, "risk_words"),
            MaxRepeatWordLength = Positive(dto.Normalise.MaxRepeatWordLength, "normalise.max_repeat_word_length"),
            MaxFragmentLength = Positive(dto.Normalise.MaxFragmentLength, "normalise.max_fragment_length"),
            DictationStyle = new DictationStyleRules(
                ContractEnum.Parse<DictationStyle>(dto.DictationStyle.Default),
                Apps(dto.DictationStyle.Clean),
                Apps(dto.DictationStyle.Verbatim)),
            Fillers = Words(dto.Fillers, "fillers"),
            NotFillers = dto.NotFillers.Select(TextNorm.Simplify).ToHashSet(StringComparer.Ordinal),
            ProtectNumbers = dto.Protected.Numbers,
            ProtectProperNouns = dto.Protected.ProperNouns,
            Negations = Words(dto.Protected.Negations, "protected.negations"),
            CorrectionMarkers = dto.SelfCorrection.Markers
                .Select(m => new CorrectionMarker(TextNorm.Parts(m.Phrase), Unit(m.Conf, $"self_correction marker '{m.Phrase}'")))
                .ToList(),
            ClosedClasses = dto.SelfCorrection.ClosedClasses.ToDictionary(
                kv => kv.Key,
                IReadOnlySet<string> (kv) => Words(kv.Value, $"self_correction.closed_classes.{kv.Key}")),
            ClosedClassPatterns = dto.SelfCorrection.ClosedClassPatterns.ToDictionary(
                kv => kv.Key,
                kv => new System.Text.RegularExpressions.Regex(kv.Value, System.Text.RegularExpressions.RegexOptions.CultureInvariant)),
            Slm = Slm(dto.Slm, runtimeOverride),
            Routing = Routing(dto.Routing),
            Act = new ActConfig { VerifyRetry = dto.Act?.VerifyRetry ?? false },
            Safety = new SafetyConfig { ConfirmRiskyOnly = dto.Safety?.ConfirmRiskyOnly ?? false },
            CapitalizeClasses = dto.Capitalize.Classes,
            CapitalizeOnlyNextToNumber = dto.Capitalize.OnlyNextToNumber.Select(TextNorm.Simplify).ToHashSet(StringComparer.Ordinal),
            NumberedMarker = Required(dto.Lists.NumberedMarker, "lists.numbered_marker"),
            BulletMarker = Required(dto.Lists.BulletMarker, "lists.bullet_marker"),
        };
    }

    private static RoutingConfig Routing(RoutingYaml? r)
    {
        var defaults = new RoutingConfig();
        if (r is null) return defaults;
        return new RoutingConfig
        {
            CommandsInTextFields = r.CommandsInTextFields,
            CommandVerbs = r.CommandVerbs is null ? defaults.CommandVerbs : Words(r.CommandVerbs, "routing.command_verbs"),
            WindowWords = r.WindowWords is null ? defaults.WindowWords : Words(r.WindowWords, "routing.window_words"),
            MaxCommandWords = r.MaxCommandWords is null ? defaults.MaxCommandWords
                : r.MaxCommandWords is >= 2 and <= 20 ? r.MaxCommandWords.Value : throw new InvalidDataException("routing.max_command_words must be 2 to 20."),
            ObjectWords = r.ObjectWords is null ? defaults.ObjectWords : Words(r.ObjectWords, "routing.object_words"),
            RequestOpeners = r.RequestOpeners is null ? defaults.RequestOpeners : Words(r.RequestOpeners, "routing.request_openers"),
            RequestClosers = r.RequestClosers is null ? defaults.RequestClosers : Words(r.RequestClosers, "routing.request_closers"),
        };
    }

    /// <summary>
    /// Turns on the named off-by-default switches for one run (ASSISTANT_SWITCHES, Phase 2): a
    /// comma list of routing.commands_in_text_fields and slm.native_tools. The file is not changed.
    /// </summary>
    public static UnderstandConfig WithSwitches(UnderstandConfig config, string? switches)
    {
        if (string.IsNullOrWhiteSpace(switches)) return config;
        foreach (var raw in switches.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            // "-name" turns a switch off (Phase 2 switches are on by default since 10 Dec, 13:17).
            var on = !raw.StartsWith('-');
            var name = raw.TrimStart('-', '+');
            config = name switch
            {
                "routing.commands_in_text_fields" or "commands_in_text_fields" => config with { Routing = config.Routing with { CommandsInTextFields = on } },
                "slm.native_tools" or "native_tools" => config with { Slm = config.Slm with { NativeTools = on } },
                "slm.context_v2" or "context_v2" => config with { Slm = config.Slm with { ContextV2 = on } },
                "slm.route_settings" or "route_settings" => config with { Slm = config.Slm with { RouteSettings = on } },
                "act.verify_retry" or "verify_retry" => config with { Act = config.Act with { VerifyRetry = on } },
                "safety.confirm_risky_only" or "confirm_risky_only" => config with { Safety = config.Safety with { ConfirmRiskyOnly = on } },
                _ => throw new InvalidDataException($"ASSISTANT_SWITCHES: unknown switch '{name}' (routing.commands_in_text_fields, slm.native_tools, slm.context_v2, slm.route_settings, act.verify_retry, safety.confirm_risky_only; -name turns one off)."),
            };
        }
        return config;
    }

    private static SlmConfig Slm(SlmYaml s, string? runtimeOverride)
    {
        var runtime = (string.IsNullOrWhiteSpace(runtimeOverride) ? s.Runtime : runtimeOverride.Trim()).ToLowerInvariant();
        if (runtime is not ("foundry_local" or SlmRuntimes.OpenVino or SlmRuntimes.Ollama or "none"))
            throw new InvalidDataException("slm.runtime must be foundry_local, openvino, ollama or none.");
        if (s.MaxSteps is < 1 or > 3) throw new InvalidDataException("slm.max_steps must be 1 to 3.");
        var mode = s.Mode.ToLowerInvariant();
        if (mode is not (SlmModes.ToolCalls or SlmModes.Planner or SlmModes.Menu)) throw new InvalidDataException("slm.mode must be planner, tool_calls or menu.");
        if (s.MaxPlanSteps is < 1 or > 10) throw new InvalidDataException("slm.max_plan_steps must be 1 to 10.");
        return new SlmConfig
        {
            Enabled = s.Enabled,
            Runtime = runtime,
            Model = s.Model,
            Endpoint = string.IsNullOrWhiteSpace(s.Endpoint) ? "auto" : s.Endpoint,
            OpenVinoEndpoint = s.OpenVinoEndpoint,
            OllamaEndpoint = string.IsNullOrWhiteSpace(s.OllamaEndpoint) ? new SlmConfig().OllamaEndpoint : s.OllamaEndpoint,
            TimeoutMs = Positive(s.TimeoutMs, "slm.timeout_ms"),
            AvailabilityRetryS = Positive(s.AvailabilityRetryS, "slm.availability_retry_s"),
            MinConfidence = Unit(s.MinConfidence, "slm.min_confidence"),
            EscalateReasons = s.EscalateReasons.ToHashSet(StringComparer.Ordinal),
            ActionWords = s.ActionWords.Select(TextNorm.Simplify).ToHashSet(StringComparer.Ordinal),
            ControlWordSimilarity = Unit(s.ControlWordSimilarity, "slm.control_word_similarity"),
            PrefilterMinWords = s.PrefilterMinWords is >= 0 and <= 50 ? s.PrefilterMinWords : throw new InvalidDataException("slm.prefilter_min_words must be 0 to 50."),
            MaxControlListChars = s.MaxControlListChars is >= 200 and <= 20000 ? s.MaxControlListChars : throw new InvalidDataException("slm.max_control_list_chars must be 200 to 20000."),
            MaxControls = Positive(s.MaxControls, "slm.max_controls"),
            MaxSteps = s.MaxSteps,
            MinAnswerConfidence = Unit(s.MinAnswerConfidence, "slm.min_answer_confidence"),
            MenuExclude = s.MenuExclude.ToHashSet(StringComparer.Ordinal),
            Mode = mode,
            // Ollama names the model by its own tag (10 Dec): ollama_tool_model, so switching the runtime is one line.
            ToolModel = runtime == SlmRuntimes.Ollama && !string.IsNullOrWhiteSpace(s.OllamaToolModel) ? s.OllamaToolModel
                : string.IsNullOrWhiteSpace(s.ToolModel) ? s.Model : s.ToolModel,
            ToolTimeoutMs = Positive(s.ToolTimeoutMs, "slm.tool_timeout_ms"),
            ColdToolTimeoutMs = Math.Max(Positive(s.ColdToolTimeoutMs, "slm.cold_tool_timeout_ms"), s.ToolTimeoutMs),
            MaxPlanSteps = s.MaxPlanSteps,
            IgnoreWeakestWords = s.IgnoreWeakestWords is >= 0 and <= 3 ? s.IgnoreWeakestWords
                : throw new InvalidDataException("slm.ignore_weakest_words must be 0 to 3."),
            NativeTools = s.NativeTools,
            ContextV2 = s.ContextV2,
            RouteSettings = s.RouteSettings,
            StepBudgetMs = s.StepBudgetMs is >= 200 and <= 20000 ? s.StepBudgetMs : throw new InvalidDataException("slm.step_budget_ms must be 200 to 20000."),
        };
    }

    private static double Unit(double? value, string name) =>
        value is >= 0 and <= 1 ? value.Value : throw new InvalidDataException($"{name} must be a number from 0 to 1.");

    private static int Positive(int value, string name) =>
        value > 0 ? value : throw new InvalidDataException($"{name} must be a positive integer.");

    private static string Required(string? value, string name) =>
        string.IsNullOrEmpty(value) ? throw new InvalidDataException($"{name} is required.") : value;

    // Word lists are compared against normalised tokens, so normalise them the same way.
    private static HashSet<string> Words(List<string> values, string name) =>
        values.Count == 0
            ? throw new InvalidDataException($"{name} must not be empty.")
            : values.Select(TextNorm.Simplify).ToHashSet(StringComparer.Ordinal);

    private static AppSet Apps(AppSetYaml dto) => new(
        dto.Apps.ToHashSet(StringComparer.OrdinalIgnoreCase),
        dto.Processes.ToHashSet(StringComparer.OrdinalIgnoreCase),
        dto.FieldKinds.Select(ContractEnum.Parse<FieldKind>).ToHashSet());
}

// ---- YAML shapes (mutable, for the deserializer only) --------------------------------------

public sealed class UnderstandYaml
{
    public ThresholdsYaml Thresholds { get; set; } = new();
    public List<string> EscapeWords { get; set; } = [];
    public List<string> ForceCommandWords { get; set; } = [];
    public PausesYaml Pauses { get; set; } = new();
    public ChainYaml Chain { get; set; } = new();
    public List<string> PoliteWords { get; set; } = [];
    public FocusedAppSuffixYaml FocusedAppSuffix { get; set; } = new();
    public List<string> DeicticWords { get; set; } = [];
    public List<string> KnownApps { get; set; } = [];
    public Dictionary<string, string> AppAliases { get; set; } = [];
    public List<string> RiskWords { get; set; } = [];
    public NormaliseYaml Normalise { get; set; } = new();
    public DictationStyleYaml DictationStyle { get; set; } = new();
    public List<string> Fillers { get; set; } = [];
    public List<string> NotFillers { get; set; } = [];
    public ProtectedYaml Protected { get; set; } = new();
    public SelfCorrectionYaml SelfCorrection { get; set; } = new();
    public CapitalizeYaml Capitalize { get; set; } = new();
    public SlmYaml Slm { get; set; } = new();
    public RoutingYaml? Routing { get; set; }
    public ActYaml? Act { get; set; }
    public SafetyYaml? Safety { get; set; }
    public ListsYaml Lists { get; set; } = new();
}

public sealed class ThresholdsYaml
{
    public double? Confident { get; set; }
    public double? ControlAccept { get; set; }
    public double? ClarifyWithin { get; set; }
    public double? ClarifyFloor { get; set; }
    public double? PartialNameFactor { get; set; }
    public double? SelfCorrectionMinConf { get; set; }
    public double? PhoneticScore { get; set; }
    public double? NoiseDictationBelow { get; set; }
    public int? NoiseDictationMaxWords { get; set; }
}

public sealed class PausesYaml
{
    public int CommandPauseMs { get; set; }
}

public sealed class ChainYaml
{
    public List<string> Connectors { get; set; } = [];
    public int MaxCommands { get; set; }
}

public sealed class SlmYaml
{
    public bool Enabled { get; set; }
    public string Runtime { get; set; } = "none";
    public string Model { get; set; } = "";
    public string Endpoint { get; set; } = "auto";
    [YamlMember(Alias = "openvino_endpoint")]
    public string OpenVinoEndpoint { get; set; } = "";
    [YamlMember(Alias = "ollama_endpoint")]
    public string OllamaEndpoint { get; set; } = "";
    public int TimeoutMs { get; set; } = 3000;
    [YamlMember(Alias = "availability_retry_s")]
    public int AvailabilityRetryS { get; set; } = 60;
    public double? MinConfidence { get; set; } = 0.6;
    public List<string> EscalateReasons { get; set; } = [];
    public List<string> ActionWords { get; set; } = [];
    public double? ControlWordSimilarity { get; set; } = 0.6;
    public int PrefilterMinWords { get; set; } = 5;
    public int MaxControlListChars { get; set; } = 1500;
    public int MaxControls { get; set; } = 50;
    public int MaxSteps { get; set; } = 3;
    public double? MinAnswerConfidence { get; set; } = 0.6;
    public List<string> MenuExclude { get; set; } = [];
    public string Mode { get; set; } = "menu";
    public string ToolModel { get; set; } = "";
    [YamlMember(Alias = "ollama_tool_model")]
    public string OllamaToolModel { get; set; } = "";
    public int ToolTimeoutMs { get; set; } = 4000;
    public int ColdToolTimeoutMs { get; set; } = 15000;
    public int MaxPlanSteps { get; set; } = 5;
    public int IgnoreWeakestWords { get; set; } = 1;
    public bool ContextV2 { get; set; }
    public bool RouteSettings { get; set; }
    public int StepBudgetMs { get; set; } = 2000;
    public bool NativeTools { get; set; }
}

public sealed class CapitalizeYaml
{
    public List<string> Classes { get; set; } = [];
    public List<string> OnlyNextToNumber { get; set; } = [];
}

public sealed class FocusedAppSuffixYaml
{
    public List<string> Prepositions { get; set; } = [];
    public List<string> Articles { get; set; } = [];
}

public sealed class NormaliseYaml
{
    public int MaxRepeatWordLength { get; set; }
    public int MaxFragmentLength { get; set; }
}

public sealed class DictationStyleYaml
{
    public string Default { get; set; } = "clean";
    public AppSetYaml Clean { get; set; } = new();
    public AppSetYaml Verbatim { get; set; } = new();
}

public sealed class AppSetYaml
{
    public List<string> Apps { get; set; } = [];
    public List<string> Processes { get; set; } = [];
    public List<string> FieldKinds { get; set; } = [];
}

public sealed class ProtectedYaml
{
    public bool Numbers { get; set; }
    public bool ProperNouns { get; set; }
    public List<string> Negations { get; set; } = [];
}

public sealed class SelfCorrectionYaml
{
    public List<MarkerYaml> Markers { get; set; } = [];
    public Dictionary<string, List<string>> ClosedClasses { get; set; } = [];
    public Dictionary<string, string> ClosedClassPatterns { get; set; } = [];
}

public sealed class MarkerYaml
{
    public string Phrase { get; set; } = "";
    public double? Conf { get; set; }
}

public sealed class ListsYaml
{
    public string? NumberedMarker { get; set; }
    public string? BulletMarker { get; set; }
}

/// <summary>understand.yaml routing (Phase 2, 10 Dec 2026): optional, every switch off by default.</summary>
public sealed class RoutingYaml
{
    public bool CommandsInTextFields { get; set; }
    public List<string>? CommandVerbs { get; set; }
    public List<string>? WindowWords { get; set; }
    public int? MaxCommandWords { get; set; }
    public List<string>? ObjectWords { get; set; }
    public List<string>? RequestOpeners { get; set; }
    public List<string>? RequestClosers { get; set; }
}

/// <summary>understand.yaml act (Phase 4, 11 Dec 2026): optional, off by default.</summary>
public sealed class ActYaml
{
    public bool VerifyRetry { get; set; }
}

/// <summary>understand.yaml safety (Phase 4, 11 Dec 2026): optional, off by default.</summary>
public sealed class SafetyYaml
{
    public bool ConfirmRiskyOnly { get; set; }
}
