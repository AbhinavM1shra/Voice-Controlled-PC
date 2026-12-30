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

    public static UnderstandConfig Parse(string yaml)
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
                : throw new InvalidDataException("thresholds.noise_dictation_max_words must be 0 or more (0: never drop)."),
            t.NearPhraseAccept is null ? 0.70 : Unit(t.NearPhraseAccept, "thresholds.near_phrase_accept"),
            t.NearPhraseLead is null ? 0.15 : Unit(t.NearPhraseLead, "thresholds.near_phrase_lead"),
            t.NearPhraseMinConfidence is null ? 0.10 : Unit(t.NearPhraseMinConfidence, "thresholds.near_phrase_min_confidence"),
            t.UnsureDictationBelow is null ? 0.35 : Unit(t.UnsureDictationBelow, "thresholds.unsure_dictation_below"),
            t.ExactCommandConfident is null ? 0.30 : Unit(t.ExactCommandConfident, "thresholds.exact_command_confident"),
            HeldAskFrom: t.HeldAskFrom is null ? 0.30 : Unit(t.HeldAskFrom, "thresholds.held_ask_from"),
            HandsFreeAskFrom: t.HandsFreeAskFrom is null ? 0.60 : Unit(t.HandsFreeAskFrom, "thresholds.hands_free_ask_from"),
            MisheardAskFrom: t.MisheardAskFrom is null ? 0.78 : Unit(t.MisheardAskFrom, "thresholds.misheard_ask_from"),
            MisheardSureFrom: t.MisheardSureFrom is null ? 0.90 : Unit(t.MisheardSureFrom, "thresholds.misheard_sure_from"));

        var escapeWords = Words(dto.EscapeWords, "escape_words");
        var forceCommandWords = Words(dto.ForceCommandWords, "force_command_words");
        // Talk and act (21 Dec 2026): in a text field, a sentence that starts with the address word ("computer, what's
        // the time") is for the assistant, not text to type, as "command ..." is.
        var chat = ChatYaml.ToConfig(dto.Chat);
        if (chat.Enabled && chat.AddressWords is [var address] && !escapeWords.Contains(address)) forceCommandWords.Add(address);
        if (escapeWords.Overlaps(forceCommandWords)) throw new InvalidDataException("escape_words and force_command_words overlap.");
        foreach (var name in dto.Capitalize.Classes.Where(c => !dto.SelfCorrection.ClosedClasses.ContainsKey(c)))
            throw new InvalidDataException($"capitalize.classes: '{name}' is not in self_correction.closed_classes.");

        return new UnderstandConfig
        {
            Thresholds = thresholds,
            EscapeWords = escapeWords,
            ForceCommandWords = forceCommandWords,
            CommandPauseMs = Positive(dto.Pauses.CommandPauseMs, "pauses.command_pause_ms"),
            HeldCommandPauseMs = Pause(dto.Pauses.HeldCommandPauseMs, "pauses.held_command_pause_ms"),
            HandsFreeCommandPauseMs = Pause(dto.Pauses.HandsFreeCommandPauseMs, "pauses.hands_free_command_pause_ms"),
            UnfinishedCommandPauseMs = Pause(dto.Pauses.UnfinishedCommandPauseMs, "pauses.unfinished_command_pause_ms"),
            ChainConnectors = Words(dto.Chain.Connectors, "chain.connectors"),
            MaxChainedCommands = Positive(dto.Chain.MaxCommands, "chain.max_commands"),
            AskPerOrder = dto.Chain.AskPerOrder,
            PoliteWords = Words(dto.PoliteWords, "polite_words"),
            AppSuffixPrepositions = Words(dto.FocusedAppSuffix.Prepositions, "focused_app_suffix.prepositions"),
            AppSuffixArticles = Words(dto.FocusedAppSuffix.Articles, "focused_app_suffix.articles"),
            DeicticWords = Words(dto.DeicticWords, "deictic_words"),
            KnownApps = Words(dto.KnownApps, "known_apps")
                .Concat(dto.DictationStyle.Clean.Apps.Concat(dto.DictationStyle.Verbatim.Apps).Select(TextNorm.Simplify))
                .ToHashSet(StringComparer.Ordinal),
            AppAliases = dto.AppAliases.Where(a => TextNorm.Simplify(a.Key).Length > 0 && !string.IsNullOrWhiteSpace(a.Value))
                .ToDictionary(a => TextNorm.Simplify(a.Key), a => a.Value.Trim(), StringComparer.Ordinal),
            UseWebsiteList = dto.UseWebsiteList,
            WebsiteList = [.. dto.Websites.Select(w => TextNorm.Simplify(w.Key).Length > 0 && !string.IsNullOrWhiteSpace(w.Value?.Address)
                ? new Website(w.Key.Trim(), w.Value.Address.Trim(), string.IsNullOrWhiteSpace(w.Value.Search) ? null : w.Value.Search.Trim())
                : throw new InvalidDataException($"websites: '{w.Key}' has no address."))],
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
            Slm = Slm(dto.Slm),
            Routing = Routing(dto.Routing),
            Matching = Matching(dto.Matching),
            Perception = Perception(dto.Perception),
            Act = new ActConfig
            {
                CheckKeys = dto.Act?.CheckKeys ?? false,
                CheckPicture = dto.Act?.CheckPicture ?? true,
                WaitUntilStill = dto.Act?.WaitUntilStill ?? true,
                CheckField = dto.Act?.CheckField ?? true,
                OneStepSearch = dto.Act?.OneStepSearch ?? true,
                PausePlans = dto.Act?.PausePlans ?? true,
            },
            Speech = new SpeechConfig { RecheckSideBySide = dto.Speech?.RecheckSideBySide ?? new SpeechConfig().RecheckSideBySide, Model = string.IsNullOrWhiteSpace(dto.Speech?.Model) ? null : dto.Speech.Model.Trim() },
            Dictation = DictationYaml.ToConfig(dto.Dictation),
            Chat = chat,
            CapitalizeClasses = dto.Capitalize.Classes,
            CapitalizeOnlyNextToNumber = dto.Capitalize.OnlyNextToNumber.Select(TextNorm.Simplify).ToHashSet(StringComparer.Ordinal),
            NumberedMarker = Required(dto.Lists.NumberedMarker, "lists.numbered_marker"),
            BulletMarker = Required(dto.Lists.BulletMarker, "lists.bullet_marker"),
            Feedback = Feedback(dto.Feedback),
            ExtraHotwords = (dto.Hotwords?.Extra ?? []).Select(h => Required(h, "hotwords.extra").Trim()).Distinct(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>understand.yaml feedback: (optional; feedback experiment 1, used only with --feedback).</summary>
    private static FeedbackConfig Feedback(FeedbackYaml? f)
    {
        var defaults = new FeedbackConfig();
        if (f is null) return defaults;
        var red = f.RedBelow is null ? defaults.RedBelow : Unit(f.RedBelow, "feedback.red_below");
        var yellow = f.YellowBelow is null ? defaults.YellowBelow : Unit(f.YellowBelow, "feedback.yellow_below");
        if (red > yellow) throw new InvalidDataException("feedback.red_below must not be above feedback.yellow_below.");
        Hotkey hotkey;
        try
        {
            hotkey = string.IsNullOrWhiteSpace(f.MarkHotkey) ? defaults.MarkHotkey : Hotkey.Parse(f.MarkHotkey);
        }
        catch (FormatException e)
        {
            throw new InvalidDataException($"feedback.mark_hotkey: {e.Message}");
        }
        return new FeedbackConfig
        {
            RedBelow = red,
            YellowBelow = yellow,
            RecentUtterances = f.RecentUtterances is null ? defaults.RecentUtterances
                : f.RecentUtterances is >= 1 and <= 20 ? f.RecentUtterances.Value : throw new InvalidDataException("feedback.recent_utterances must be 1 to 20."),
            MarkHotkey = hotkey,
        };
    }

    private static RoutingConfig Routing(RoutingYaml? r)
    {
        var defaults = new RoutingConfig();
        if (r is null) return defaults;
        return new RoutingConfig
        {
            CommandVerbs = r.CommandVerbs is null ? defaults.CommandVerbs : Words(r.CommandVerbs, "routing.command_verbs"),
            WindowWords = r.WindowWords is null ? defaults.WindowWords : Words(r.WindowWords, "routing.window_words"),
            MaxCommandWords = r.MaxCommandWords is null ? defaults.MaxCommandWords
                : r.MaxCommandWords is >= 2 and <= 20 ? r.MaxCommandWords.Value : throw new InvalidDataException("routing.max_command_words must be 2 to 20."),
            ObjectWords = r.ObjectWords is null ? defaults.ObjectWords : Words(r.ObjectWords, "routing.object_words"),
            RequestOpeners = r.RequestOpeners is null ? defaults.RequestOpeners : Words(r.RequestOpeners, "routing.request_openers"),
            RequestClosers = r.RequestClosers is null ? defaults.RequestClosers : Words(r.RequestClosers, "routing.request_closers"),
            GoalsInTextFields = r.GoalsInTextFields ?? true,
            ModeFollowsFocus = r.ModeFollowsFocus ?? defaults.ModeFollowsFocus,
            GoalVerbs = r.GoalVerbs is null ? defaults.GoalVerbs : Words(r.GoalVerbs, "routing.goal_verbs"),
            GoalObjects = r.GoalObjects is null ? defaults.GoalObjects : Words(r.GoalObjects, "routing.goal_objects"),
        };
    }

    private static PerceptionConfig Perception(PerceptionYaml? p)
    {
        var d = new PerceptionConfig();
        if (p is null) return d;
        int Range(int? value, int fallback, int min, int max, string name) =>
            value is null ? fallback : value >= min && value <= max ? value.Value : throw new InvalidDataException($"perception.{name} must be {min} to {max}.");
        return new PerceptionConfig
        {
            Enabled = p.Enabled ?? d.Enabled,
            SecondChance = p.SecondChance ?? d.SecondChance,
            SparseBelow = Range(p.SparseBelow, d.SparseBelow, 0, 100, "sparse_below"),
            UnnamedAtLeast = Range(p.UnnamedAtLeast, d.UnnamedAtLeast, 1, 1000, "unnamed_at_least"),
            AlwaysFor = p.AlwaysFor is null ? d.AlwaysFor : p.AlwaysFor.Select(s => s.Trim()).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase),
            OcrFactor = p.OcrFactor is null ? d.OcrFactor : Unit(p.OcrFactor, "perception.ocr_factor"),
            UiaOcrFactor = p.UiaOcrFactor is null ? d.UiaOcrFactor : Unit(p.UiaOcrFactor, "perception.uia_ocr_factor"),
            TimeoutMs = Range(p.TimeoutMs, d.TimeoutMs, 100, 10_000, "timeout_ms"),
            CacheMs = Range(p.CacheMs, d.CacheMs, 0, 60_000, "cache_ms"),
        };
    }

    private static MatchingConfig Matching(MatchingYaml? m)
    {
        if (m is null) return new MatchingConfig();
        var canonical = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in m.Equivalents)
        {
            var words = group.Select(TextNorm.Simplify).ToList();
            if (words.Count < 2 || words.Any(w => w.Length == 0 || w.Contains(' ')))
                throw new InvalidDataException($"matching.equivalents: [{string.Join(", ", group)}] needs two or more single words.");
            foreach (var w in words)
            {
                if (!canonical.TryAdd(w, words[0]))
                    throw new InvalidDataException($"matching.equivalents: '{w}' is in more than one group.");
            }
        }
        var glue = Words(m.GlueWords, "matching.glue_words");
        var both = glue.Where(canonical.ContainsKey).ToList();
        if (both.Count > 0) throw new InvalidDataException($"matching: glue words in an equivalence group: {string.Join(", ", both)}");
        return new MatchingConfig
        {
            Enabled = m.Enabled,
            GlueWords = glue,
            Canonical = canonical,
            GlueCost = Unit(m.GlueCost, "matching.glue_cost"),
            SwapCost = Unit(m.SwapCost, "matching.swap_cost"),
            Accept = Unit(m.Accept, "matching.accept"),
            MinWords = Positive(m.MinWords, "matching.min_words"),
            // Stored canonical ("begin" -> "start"), as the matcher compares them.
            OptionalLeadWords = m.OptionalLeadWords.Select(TextNorm.Simplify).Select(w => canonical.TryGetValue(w, out var head) ? head : w).ToHashSet(StringComparer.Ordinal),
            NearMissExtraWords = m.NearMissExtraWords >= 0 ? m.NearMissExtraWords : throw new InvalidDataException("matching.near_miss_extra_words must be 0 or more."),
            NearMissWordsOver = m.NearMissWordsOver >= 0 ? m.NearMissWordsOver : throw new InvalidDataException("matching.near_miss_words_over must be 0 or more."),
        };
    }

    private static SlmConfig Slm(SlmYaml s)
    {
        if (s.MaxSteps is < 1 or > 3) throw new InvalidDataException("slm.max_steps must be 1 to 3.");
        if (s.MaxPlanSteps is < 1 or > 10) throw new InvalidDataException("slm.max_plan_steps must be 1 to 10.");
        return new SlmConfig
        {
            Enabled = s.Enabled,
            Model = s.Model,
            OpenVinoEndpoint = s.OpenVinoEndpoint,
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
            ToolModel = string.IsNullOrWhiteSpace(s.ToolModel) ? s.Model : s.ToolModel,
            ToolTimeoutMs = Positive(s.ToolTimeoutMs, "slm.tool_timeout_ms"),
            ColdToolTimeoutMs = Math.Max(Positive(s.ColdToolTimeoutMs, "slm.cold_tool_timeout_ms"), s.ToolTimeoutMs),
            MaxPlanSteps = s.MaxPlanSteps,
            IgnoreWeakestWords = s.IgnoreWeakestWords is >= 0 and <= 3 ? s.IgnoreWeakestWords
                : throw new InvalidDataException("slm.ignore_weakest_words must be 0 to 3."),
            StepBudgetMs = s.StepBudgetMs is >= 200 and <= 20000 ? s.StepBudgetMs : throw new InvalidDataException("slm.step_budget_ms must be 200 to 20000."),
            FirstCallTimeoutMs = s.FirstCallTimeoutMs is >= 500 and <= 60000 ? s.FirstCallTimeoutMs : throw new InvalidDataException("slm.first_call_timeout_ms must be 500 to 60000."),
            PlanBudgetMs = s.PlanBudgetMs is >= 1000 and <= 120000 ? s.PlanBudgetMs : throw new InvalidDataException("slm.plan_budget_ms must be 1000 to 120000."),
            Vision = Vision(s.Vision),
            PlanCache = s.PlanCache ?? false,
            ExampleCount = s.ExampleCount switch
            {
                null => 3,
                >= 0 and <= 8 => s.ExampleCount.Value,
                _ => throw new InvalidDataException("slm.example_count must be 0 to 8."),
            },
            ToolSubset = s.ToolSubset ?? false,
            RecentCommands = s.RecentCommands?.Trim().ToLowerInvariant().Replace('-', '_') switch
            {
                null or "" or "always" => RecentCommandsMode.Always,
                "when_referenced" => RecentCommandsMode.WhenReferenced,
                "never" => RecentCommandsMode.Never,
                _ => throw new InvalidDataException($"slm.recent_commands must be always, when_referenced or never, not \"{s.RecentCommands}\"."),
            },
            Sampling = Sampling(s.Sampling),
            RelatedClicks = s.RelatedClicks ?? true,
            CoverAll = s.CoverAll ?? true,
            StreamLines = s.StreamLines ?? true,
            Think = s.Think?.Trim().ToLowerInvariant() switch
            {
                null or "" or "off" or "false" => ThinkMode.Off,
                "capped" => ThinkMode.Capped,
                "full" or "on" or "true" => ThinkMode.Full,
                _ => throw new InvalidDataException($"slm.think must be off, capped or full, not \"{s.Think}\"."),
            },
            ThinkTokens = s.ThinkTokens is null ? 160 : s.ThinkTokens is >= 16 and <= 4096 ? s.ThinkTokens.Value : throw new InvalidDataException("slm.think_tokens must be 16 to 4096."),
            ThinkForAll = s.ThinkFor?.Trim().ToLowerInvariant() switch
            {
                null or "" or "talk" => false,
                "all" => true,
                _ => throw new InvalidDataException($"slm.think_for must be talk or all, not \"{s.ThinkFor}\"."),
            },
            ThinkTimeoutMs = s.ThinkTimeoutMs is null ? 30000 : s.ThinkTimeoutMs is >= 0 and <= 300_000 ? s.ThinkTimeoutMs.Value : throw new InvalidDataException("slm.think_timeout_ms must be 0 to 300000."),
            RecentSaid = s.RecentSaid is null ? 3 : s.RecentSaid is >= 0 and <= 10 ? s.RecentSaid.Value : throw new InvalidDataException("slm.recent_said must be 0 to 10."),
            StepResults = s.StepResults ?? true,
            GoalAgent = s.GoalAgent ?? true,
            GoalLane = s.GoalLane ?? false,
            GoalLaneSecondLook = s.GoalLaneSecondLook ?? false,
            Recipes = s.Recipes ?? true,
            Planner = s.Planner?.Trim().ToLowerInvariant() switch
            {
                null or "" or "v1" => PlannerVersion.V1,
                "v2" => PlannerVersion.V2,
                _ => throw new InvalidDataException($"slm.planner must be v1 or v2, not \"{s.Planner}\"."),
            },
            ShortControls = s.ShortControls switch
            {
                null => 20,
                >= 0 and <= 60 => s.ShortControls.Value,
                _ => throw new InvalidDataException("slm.short_controls must be 0 to 60."),
            },
            ShortExamples = s.ShortExamples switch
            {
                null => 10,
                >= 0 and <= 20 => s.ShortExamples.Value,
                _ => throw new InvalidDataException("slm.short_examples must be 0 to 20."),
            },
            GoalRounds = s.GoalRounds switch
            {
                null => 3,
                >= 1 and <= 6 => s.GoalRounds.Value,
                _ => throw new InvalidDataException("slm.goal_rounds must be 1 to 6."),
            },
        };
    }

    private static SamplingConfig Sampling(SamplingYaml? y)
    {
        if (y is null) return new SamplingConfig();
        return new SamplingConfig
        {
            Temperature = y.Temperature is null ? 0 : y.Temperature is >= 0 and <= 2 ? y.Temperature.Value : throw new InvalidDataException("slm.sampling.temperature must be 0 to 2."),
            TopP = y.TopP is null or (> 0 and <= 1) ? y.TopP : throw new InvalidDataException("slm.sampling.top_p must be above 0, up to 1."),
            TopK = y.TopK is null or (>= 1 and <= 1000) ? y.TopK : throw new InvalidDataException("slm.sampling.top_k must be 1 to 1000."),
            PresencePenalty = y.PresencePenalty is null or (>= -2 and <= 2) ? y.PresencePenalty : throw new InvalidDataException("slm.sampling.presence_penalty must be -2 to 2."),
            Seed = y.Seed,
        };
    }

    private static VisionConfig Vision(VisionYaml? v)
    {
        var d = new VisionConfig();
        if (v is null) return d;
        int Range(int? value, int fallback, int min, int max, string name) =>
            value is null ? fallback : value >= min && value <= max ? value.Value : throw new InvalidDataException($"slm.vision.{name} must be {min} to {max}.");
        return new VisionConfig
        {
            Enabled = v.Enabled ?? d.Enabled,
            Models = v.Models is null ? d.Models : [.. v.Models.Select(m => m.Trim()).Where(m => m.Length > 0)],
            MaxImageWidth = Range(v.MaxImageWidth, d.MaxImageWidth, 320, 3840, "max_image_width"),
            JpegQuality = Range(v.JpegQuality, d.JpegQuality, 30, 95, "jpeg_quality"),
            MaxMarks = Range(v.MaxMarks, d.MaxMarks, 1, 300, "max_marks"),
            CaptureTimeoutMs = Range(v.CaptureTimeoutMs, d.CaptureTimeoutMs, 50, 5000, "capture_timeout_ms"),
            ExtraTimeoutMs = Range(v.ExtraTimeoutMs, d.ExtraTimeoutMs, 0, 60000, "extra_timeout_ms"),
            PointScale = v.PointScale switch
            {
                null => d.PointScale,
                0 or (>= 100 and <= 10000) => v.PointScale.Value,
                _ => throw new InvalidDataException("slm.vision.point_scale must be 0 (image pixels) or 100 to 10000."),
            },
            Aim = v.Aim ?? d.Aim,
            FastClick = v.FastClick ?? d.FastClick,
            ClickVerbs = v.ClickVerbs is null ? d.ClickVerbs
                : v.ClickVerbs.Select(w => string.Join(' ', w.ToLowerInvariant().Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))).Where(w => w.Length > 0).ToList() is { Count: > 0 } verbs
                    ? verbs : throw new InvalidDataException("slm.vision.click_verbs must not be empty."),
            AimTimeoutMs = Range(v.AimTimeoutMs, d.AimTimeoutMs, 500, 30000, "aim_timeout_ms"),
            Mode = v.Mode?.Trim().ToLowerInvariant().Replace('-', '_') switch
            {
                null or "" => d.Mode,
                "on_demand" => VisionMode.OnDemand,
                "always" => VisionMode.Always,
                "off" => VisionMode.Off,
                _ => throw new InvalidDataException($"slm.vision.mode must be on_demand, always or off, not \"{v.Mode}\"."),
            },
            Model = v.Model is null ? d.Model : v.Model.Trim(),
            VisualCues = v.VisualCues is null ? d.VisualCues : Phrases(v.VisualCues),
            ScreenQuestions = v.ScreenQuestions is null ? d.ScreenQuestions : Phrases(v.ScreenQuestions),
            ClickMatch = v.ClickMatch is null ? d.ClickMatch : Unit(v.ClickMatch, "slm.vision.click_match"),
        };
    }

    /// <summary>Lower case, single spaces, "double-click" as "double click"; empty ones dropped.</summary>
    private static List<string> Phrases(IEnumerable<string> phrases) =>
        [.. phrases.Select(w => string.Join(' ', w.ToLowerInvariant().Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))).Where(w => w.Length > 0)];

    private static double Unit(double? value, string name) =>
        value is >= 0 and <= 1 ? value.Value : throw new InvalidDataException($"{name} must be a number from 0 to 1.");

    private static int Positive(int value, string name) =>
        value > 0 ? value : throw new InvalidDataException($"{name} must be a positive integer.");

    private static int Pause(int value, string name) =>
        value is >= 0 and <= 5000 ? value : throw new InvalidDataException($"{name} must be 0 to 5000.");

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
    public bool UseWebsiteList { get; set; }
    public Dictionary<string, WebsiteYaml> Websites { get; set; } = [];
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
    public MatchingYaml? Matching { get; set; }
    public PerceptionYaml? Perception { get; set; }
    public ActYaml? Act { get; set; }
    public SpeechYaml? Speech { get; set; }
    public DictationYaml? Dictation { get; set; }
    public ChatYaml? Chat { get; set; }
    public ListsYaml Lists { get; set; } = new();
    public FeedbackYaml? Feedback { get; set; }
    public HotwordsYaml? Hotwords { get; set; }
    /// <summary>
    /// gesture: (vision lane, 18 Dec 2026): read by Assistant.Vision.Core (GestureConfig), not by Part 2, and used
    /// only with Assistant.Voice --gesture. Accepted here so the strict loader does not reject the section.
    /// </summary>
    public Dictionary<object, object>? Gesture { get; set; }
}

/// <summary>understand.yaml hotwords: optional (feedback round 3).</summary>
public sealed class HotwordsYaml
{
    public List<string>? Extra { get; set; }
}

/// <summary>understand.yaml feedback: optional (feedback experiment 1).</summary>
public sealed class FeedbackYaml
{
    public double? RedBelow { get; set; }
    public double? YellowBelow { get; set; }
    public int? RecentUtterances { get; set; }
    public string? MarkHotkey { get; set; }
}

/// <summary>understand.yaml perception (screen perception, Week 4, 16 Dec 2026).</summary>
public sealed class PerceptionYaml
{
    public bool? Enabled { get; set; }
    public bool? SecondChance { get; set; }
    public int? SparseBelow { get; set; }
    public int? UnnamedAtLeast { get; set; }
    public List<string>? AlwaysFor { get; set; }
    public double? OcrFactor { get; set; }
    public double? UiaOcrFactor { get; set; }
    public int? TimeoutMs { get; set; }
    public int? CacheMs { get; set; }
}

/// <summary>understand.yaml matching: optional (off when absent).</summary>
public sealed class MatchingYaml
{
    public bool Enabled { get; set; } = true;
    public List<string> GlueWords { get; set; } = [];
    public List<List<string>> Equivalents { get; set; } = [];
    public double? GlueCost { get; set; }
    public double? SwapCost { get; set; }
    public double? Accept { get; set; }
    public int MinWords { get; set; } = 2;
    public List<string> OptionalLeadWords { get; set; } = [];
    public int NearMissExtraWords { get; set; } = 2;
    public int NearMissWordsOver { get; set; } = 2;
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
    public double? NearPhraseAccept { get; set; }
    public double? NearPhraseLead { get; set; }
    public double? NearPhraseMinConfidence { get; set; }
    public double? UnsureDictationBelow { get; set; }
    public double? ExactCommandConfident { get; set; }
    public double? HeldAskFrom { get; set; }
    public double? HandsFreeAskFrom { get; set; }
    public double? MisheardAskFrom { get; set; }
    public double? MisheardSureFrom { get; set; }
}

public sealed class WebsiteYaml
{
    public string Address { get; set; } = "";
    public string? Search { get; set; }
}

public sealed class PausesYaml
{
    public int CommandPauseMs { get; set; }
    public int HeldCommandPauseMs { get; set; } = 1200;
    public int HandsFreeCommandPauseMs { get; set; } = 700;
    public int UnfinishedCommandPauseMs { get; set; } = 2500;
}

public sealed class ChainYaml
{
    public List<string> Connectors { get; set; } = [];
    public int MaxCommands { get; set; }
    public bool AskPerOrder { get; set; }
}

public sealed class SlmYaml
{
    public bool Enabled { get; set; }
    public string Model { get; set; } = "";
    [YamlMember(Alias = "openvino_endpoint")]
    public string OpenVinoEndpoint { get; set; } = "";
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
    public string ToolModel { get; set; } = "";
    public int ToolTimeoutMs { get; set; } = 4000;
    public int ColdToolTimeoutMs { get; set; } = 15000;
    public int MaxPlanSteps { get; set; } = 5;
    public int IgnoreWeakestWords { get; set; } = 1;
    public int StepBudgetMs { get; set; } = 2000;
    public int FirstCallTimeoutMs { get; set; } = 6000;
    public int PlanBudgetMs { get; set; } = 15000;
    public VisionYaml? Vision { get; set; }
    public bool? PlanCache { get; set; }
    public int? ExampleCount { get; set; }
    public bool? ToolSubset { get; set; }
    public string? RecentCommands { get; set; }
    public SamplingYaml? Sampling { get; set; }
    public bool? RelatedClicks { get; set; }
    public bool? CoverAll { get; set; }
    public bool? StreamLines { get; set; }
    public string? Think { get; set; }
    public int? ThinkTokens { get; set; }
    public string? ThinkFor { get; set; }
    public int? ThinkTimeoutMs { get; set; }
    public int? RecentSaid { get; set; }
    public bool? StepResults { get; set; }
    public bool? GoalAgent { get; set; }
    public bool? GoalLane { get; set; }
    public bool? GoalLaneSecondLook { get; set; }
    public bool? Recipes { get; set; }
    public string? Planner { get; set; }
    public int? ShortControls { get; set; }
    public int? ShortExamples { get; set; }
    public int? GoalRounds { get; set; }
}

/// <summary>understand.yaml slm.sampling (Phase 1, 17 Dec 2026).</summary>
public sealed class SamplingYaml
{
    public double? Temperature { get; set; }
    public double? TopP { get; set; }
    public int? TopK { get; set; }
    public double? PresencePenalty { get; set; }
    public int? Seed { get; set; }
}

/// <summary>understand.yaml act (Phase 1, 17 Dec 2026): switches read by Blocks 9 + 10.</summary>
public sealed class ActYaml
{
    public bool? CheckKeys { get; set; }
    public bool? CheckPicture { get; set; }
    public bool? WaitUntilStill { get; set; }
    public bool? CheckField { get; set; }
    public bool? OneStepSearch { get; set; }
    public bool? PausePlans { get; set; }
}

/// <summary>understand.yaml speech (23 Dec 2026): switches for the speech recogniser.</summary>
public sealed class SpeechYaml
{
    public bool? RecheckSideBySide { get; set; }
    public string? Model { get; set; }
}

/// <summary>understand.yaml slm.vision (vision plan, Week 2, 17 Dec 2026).</summary>
public sealed class VisionYaml
{
    public bool? Enabled { get; set; }
    public List<string>? Models { get; set; }
    public int? MaxImageWidth { get; set; }
    public int? JpegQuality { get; set; }
    public int? MaxMarks { get; set; }
    public int? CaptureTimeoutMs { get; set; }
    public int? ExtraTimeoutMs { get; set; }
    public int? PointScale { get; set; }
    public bool? Aim { get; set; }
    public bool? FastClick { get; set; }
    public List<string>? ClickVerbs { get; set; }
    public int? AimTimeoutMs { get; set; }
    public string? Mode { get; set; }
    public string? Model { get; set; }
    public List<string>? VisualCues { get; set; }
    public List<string>? ScreenQuestions { get; set; }
    public double? ClickMatch { get; set; }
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

/// <summary>understand.yaml routing: optional.</summary>
public sealed class RoutingYaml
{
    public List<string>? CommandVerbs { get; set; }
    public List<string>? WindowWords { get; set; }
    public int? MaxCommandWords { get; set; }
    public List<string>? ObjectWords { get; set; }
    public List<string>? RequestOpeners { get; set; }
    public List<string>? RequestClosers { get; set; }
    public bool? GoalsInTextFields { get; set; }
    public bool? ModeFollowsFocus { get; set; }
    public List<string>? GoalVerbs { get; set; }
    public List<string>? GoalObjects { get; set; }
}
