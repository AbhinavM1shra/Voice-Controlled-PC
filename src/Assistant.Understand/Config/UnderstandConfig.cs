using Assistant.Contracts;

namespace Assistant.Understand.Config;

public sealed record Thresholds(
    double Confident,
    double ControlAccept,
    double ClarifyWithin,
    double ClarifyFloor,
    double PartialNameFactor,
    double SelfCorrectionMinConf,
    double PhoneticScore,
    // Practice-run gap 4 (10 Dec 2026): a dictation of at most NoiseMaxWords words heard below
    // NoiseBelow is noise (a cough, a chair, a mumble), not text: kind none, reason noise.
    double NoiseBelow = 0.30,
    int NoiseMaxWords = 2);

public sealed record AppSet(
    IReadOnlySet<string> Apps,
    IReadOnlySet<string> Processes,
    IReadOnlySet<FieldKind> FieldKinds)
{
    public bool Contains(ScreenSnapshot screen) =>
        Apps.Contains(screen.FocusedApp.Name)
        || Processes.Contains(screen.FocusedApp.Process)
        || (screen.FocusedField is { } field && FieldKinds.Contains(field.Kind));
}

/// <summary>Block 6b settings (understand.yaml slm:).</summary>
public sealed record SlmConfig
{
    public bool Enabled { get; init; }
    public string Runtime { get; init; } = "none";
    public string Model { get; init; } = "";
    public string Endpoint { get; init; } = "auto";
    public string OpenVinoEndpoint { get; init; } = "";
    /// <summary>Ollama's OpenAI API (slm.runtime ollama).</summary>
    public string OllamaEndpoint { get; init; } = "http://127.0.0.1:11434/v1";
    public int TimeoutMs { get; init; } = 3000;
    public int AvailabilityRetryS { get; init; } = 60;
    public double MinConfidence { get; init; } = 0.6;
    public IReadOnlySet<string> EscalateReasons { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> ActionWords { get; init; } = new HashSet<string>();
    public double ControlWordSimilarity { get; init; } = 0.6;
    /// <summary>An utterance of at least this many words passes the pre-filter with no action word (0: off). Field run 10 Dec: natural requests are long; the planner answers none quickly for talk.</summary>
    public int PrefilterMinWords { get; init; } = 5;
    /// <summary>Planner prompt: the CONTROLS line stops at about this many characters (10 Dec 2026: keeps the prompt near 1,000 tokens).</summary>
    public int MaxControlListChars { get; init; } = 1500;
    public int MaxControls { get; init; } = 50;
    public int MaxSteps { get; init; } = 3;
    /// <summary>The model's own confidence needed to act on a pick; below it, a silent kind none.</summary>
    public double MinAnswerConfidence { get; init; } = 0.6;
    /// <summary>Command ids (commands.yaml) never put on the menu: the model must not guess these.</summary>
    public IReadOnlySet<string> MenuExclude { get; init; } = new HashSet<string>();

    // Issue 7 (decision 5): tool calls with multi-step plans.
    /// <summary>tool_calls: the model calls one function per contract action (Qwen3-4B); menu: it picks a menu number (Phi-4-mini). tool_calls falls back to menu when the server has no tool model.</summary>
    public string Mode { get; init; } = SlmModes.Menu;
    /// <summary>The alias of the tool-calling model, looked up in /models like <see cref="Model"/>.</summary>
    public string ToolModel { get; init; } = "";
    /// <summary>The time a tool-call answer may take (it writes JSON, not one token).</summary>
    public int ToolTimeoutMs { get; init; } = 4000;
    /// <summary>The tool timeout until the server has answered once: the first request compiles the model on the GPU (field run 10 Dec 2026: 4 s was not enough).</summary>
    public int ColdToolTimeoutMs { get; init; } = 15000;
    /// <summary>The most steps one tool-call answer may have (calls beyond it reject the whole answer).</summary>
    public int MaxPlanSteps { get; init; } = 5;
    /// <summary>
    /// Block 6b's speech confidence skips this many of the least sure words, in an utterance of at
    /// least this many + 2 words: one misheard word ("switch to Word and go down a bit", "Word" at
    /// 0.29) no longer keeps a clear sentence from the model. 0: the lowest word, as before.
    /// </summary>
    public int IgnoreWeakestWords { get; init; } = 1;
    /// <summary>
    /// Phase 2 (10 Dec 2026), off by default: the planner also offers system_get, system_set and
    /// open (the native capability layer). Off: its tools and prompt are exactly as before.
    /// </summary>
    public bool NativeTools { get; init; }
    /// <summary>
    /// Phase 3 (10 Dec 2026), off by default: the planner sees the screen grouped by landmark and
    /// ranked by the words, a state line, CATALOG and EXAMPLES retrieved for the words, and gets the
    /// pattern-typed ui_* tools and ui_find. Off: exactly the Phase 2 planner.
    /// </summary>
    public bool ContextV2 { get; init; }

    /// <summary>
    /// Phase 4 (off by default): a request whose words strongly name one settings property or page
    /// (every name word heard, one clear winner) and hold a set/turn/open verb is sent with that
    /// tool named (tool_choice), which the server enforces.
    /// </summary>
    public bool RouteSettings { get; init; }

    /// <summary>Phase 3 (context v2, streamed plans): the most time between one complete step and the next before the plan is cut there.</summary>
    public int StepBudgetMs { get; init; } = 2000;
}

/// <summary>
/// understand.yaml routing (Phase 2, 10 Dec 2026). Every switch is off by default, so routing is
/// exactly as before unless it is turned on.
/// </summary>
public sealed record RoutingConfig
{
    /// <summary>
    /// On: in a text field, a short utterance that starts with a command verb and names an app or
    /// the window ("close notepad", "go to calculator") is routed as a command, as it is with no
    /// text field in front; the grammar or block 6b (where Block 9 always asks) takes it from there.
    /// Off: it is typed, as before.
    /// </summary>
    public bool CommandsInTextFields { get; init; }
    /// <summary>The first word of such an utterance (after fillers and "please"), simplified.</summary>
    public IReadOnlySet<string> CommandVerbs { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "open", "close", "minimise", "minimize", "maximise", "maximize", "restore", "switch", "launch", "quit", "exit", "go" };
    /// <summary>Words that name the window when no app is named ("restore the window", "close this").</summary>
    public IReadOnlySet<string> WindowWords { get; init; } = new HashSet<string>(StringComparer.Ordinal) { "window", "app", "this", "it" };
    /// <summary>Longer utterances are dictation, whatever their first word.</summary>
    public int MaxCommandWords { get; init; } = 8;
    /// <summary>
    /// Phase 4 (10 Dec, 22:09): what a command in a text field ends with besides an app or a control
    /// on screen ("close this tab", "hide the status bar"). Each is one or more simplified words.
    /// </summary>
    public IReadOnlySet<string> ObjectWords { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "window", "tab", "tabs", "app", "application", "program", "status bar", "toolbar", "menu", "menu bar", "ribbon", "sidebar", "side bar", "panel", "pane", "title bar", "address bar", "search bar" };
    /// <summary>Phase 4: the request form's opening ("could you", "please"); words said before the verb.</summary>
    public IReadOnlySet<string> RequestOpeners { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "could you", "can you", "would you", "will you", "could you please", "can you please", "would you please", "please", "kindly" };
    /// <summary>Phase 4: the request form's ending ("for me", "please").</summary>
    public IReadOnlySet<string> RequestClosers { get; init; } = new HashSet<string>(StringComparer.Ordinal) { "for me", "please", "for me please", "again", "now", "for me again" };
}

/// <summary>slm.mode values.</summary>
public static class SlmModes
{
    public const string ToolCalls = "tool_calls";
    /// <summary>Typed step tools, the whole request planned at once, steps run one at a time (10 Dec 2026 redesign).</summary>
    public const string Planner = "planner";

    /// <summary>Whether the mode asks with tools (and so needs slm.tool_model).</summary>
    public static bool UsesTools(string mode) => mode is ToolCalls or Planner;
    public const string Menu = "menu";
}

/// <summary>slm.runtime values (foundry_local, openvino, ollama, none).</summary>
public static class SlmRuntimes
{
    public const string OpenVino = "openvino";
    public const string Ollama = "ollama";
}

public sealed record DictationStyleRules(DictationStyle Default, AppSet Clean, AppSet Verbatim);

/// <param name="Tokens">The marker split into normalised words ("i mean" -> [i, mean]).</param>
public sealed record CorrectionMarker(IReadOnlyList<string> Tokens, double Conf);

/// <summary>Everything in data/understand.yaml, validated.</summary>
public sealed record UnderstandConfig
{
    public required Thresholds Thresholds { get; init; }
    /// <summary>"literal" / "type": the rest of the utterance is always dictation.</summary>
    public required IReadOnlySet<string> EscapeWords { get; init; }
    /// <summary>"command": the rest of the utterance is always a command (kind none if it does not match).</summary>
    public required IReadOnlySet<string> ForceCommandWords { get; init; }
    /// <summary>A command phrase between internal gaps this long is split out of a dictated utterance.</summary>
    public required int CommandPauseMs { get; init; }
    /// <summary>"and" / "then": join chained commands in command mode (dropped).</summary>
    public IReadOnlySet<string> ChainConnectors { get; init; } = new HashSet<string>();
    /// <summary>Installed apps from Block 12's app index (simplified spoken names): the &lt;app&gt; slot accepts them too. Empty unless a host adds them.</summary>
    public IReadOnlySet<string> InstalledApps { get; init; } = new HashSet<string>();
    /// <summary>The most commands one utterance may chain; below 2 turns chaining off.</summary>
    public int MaxChainedCommands { get; init; }
    /// <summary>"please": skipped at the start of a command, like fillers.</summary>
    public required IReadOnlySet<string> PoliteWords { get; init; }
    /// <summary>"on" / "in" before the focused app's name at the end of a command.</summary>
    public required IReadOnlySet<string> AppSuffixPrepositions { get; init; }
    /// <summary>"the", optional between the preposition and the app's name.</summary>
    public required IReadOnlySet<string> AppSuffixArticles { get; init; }
    public required IReadOnlySet<string> DeicticWords { get; init; }
    /// <summary>
    /// App names the grammar's &lt;app&gt; slot accepts, simplified ("visual studio code"): known_apps
    /// plus the dictation_style apps. Any other name goes to block 6b, which may still name it.
    /// </summary>
    public required IReadOnlySet<string> KnownApps { get; init; }
    /// <summary>
    /// Other spoken names for an app (understand.yaml app_aliases, practice-run gap 6, 10 Dec 2026):
    /// simplified alias ("vs code") -> the name args.app gets ("Visual Studio Code"). The &lt;app&gt; slot
    /// accepts the aliases; they are not known_apps, so 6b's other-app guard does not see "code".
    /// </summary>
    public IReadOnlyDictionary<string, string> AppAliases { get; init; } = new Dictionary<string, string>();
    /// <summary>
    /// For Block 9, not Part 2: an invoke on a control whose name holds one of these (simplified)
    /// words or phrases always asks first ("send", "sign out").
    /// </summary>
    public IReadOnlySet<string> RiskWords { get; init; } = new HashSet<string>();
    public required int MaxRepeatWordLength { get; init; }
    public required int MaxFragmentLength { get; init; }
    public required DictationStyleRules DictationStyle { get; init; }
    public required IReadOnlySet<string> Fillers { get; init; }
    /// <summary>Real words that look like a stretched filler ("err" = "er" + r): never fillers.</summary>
    public IReadOnlySet<string> NotFillers { get; init; } = new HashSet<string>();
    public required bool ProtectNumbers { get; init; }
    public required bool ProtectProperNouns { get; init; }
    public required IReadOnlySet<string> Negations { get; init; }
    public required IReadOnlyList<CorrectionMarker> CorrectionMarkers { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlySet<string>> ClosedClasses { get; init; }
    /// <summary>Class membership by shape (digits, clock times), matched on <see cref="Text.TextNorm.ClassToken"/>.</summary>
    public required IReadOnlyDictionary<string, System.Text.RegularExpressions.Regex> ClosedClassPatterns { get; init; }
    /// <summary>Closed classes whose words get a capital letter in clean style (weekdays, months).</summary>
    public IReadOnlyList<string> CapitalizeClasses { get; init; } = [];
    /// <summary>Of those, words that are also ordinary words ("may"): capitalised only next to a number.</summary>
    public IReadOnlySet<string> CapitalizeOnlyNextToNumber { get; init; } = new HashSet<string>();
    public SlmConfig Slm { get; init; } = new();
    /// <summary>understand.yaml routing (Phase 2): optional; every switch off by default.</summary>
    public RoutingConfig Routing { get; init; } = new();
    /// <summary>Phase 4 (11 Dec 2026): Block 10 options that are read from understand.yaml; the hosts pass them on.</summary>
    public ActConfig Act { get; init; } = new();
    /// <summary>Phase 4 (11 Dec 2026): Block 9 options that are read from understand.yaml; the hosts pass them on.</summary>
    public SafetyConfig Safety { get; init; } = new();
    public required string NumberedMarker { get; init; }
    public required string BulletMarker { get; init; }

    /// <summary>
    /// True if a simplified word is a filler, or a filler with letters held longer: "ummmm",
    /// "uhhh" and "hmmmm" count; "hm" (shorter than "hmm") and anything in <see cref="NotFillers"/> do not.
    /// </summary>
    public bool IsFiller(string simplified)
    {
        if (Fillers.Contains(simplified)) return true;
        if (NotFillers.Contains(simplified)) return false;
        var word = Runs(simplified);
        foreach (var filler in Fillers)
        {
            var f = Runs(filler);
            if (f.Count == word.Count && f.Zip(word).All(p => p.First.Letter == p.Second.Letter && p.Second.Length >= p.First.Length))
                return true;
        }
        return false;
    }

    /// <summary>"hmmm" -> [(h,1), (m,3)].</summary>
    private static List<(char Letter, int Length)> Runs(string s)
    {
        var runs = new List<(char Letter, int Length)>();
        foreach (var c in s)
        {
            if (runs.Count > 0 && runs[^1].Letter == c) runs[^1] = (c, runs[^1].Length + 1);
            else runs.Add((c, 1));
        }
        return runs;
    }
}

/// <summary>understand.yaml act (Phase 4, 11 Dec 2026).</summary>
public sealed record ActConfig
{
    /// <summary>A step whose after-check fails is tried once more on its other path (API then UI, UI then keys). Off by default.</summary>
    public bool VerifyRetry { get; init; }
}

/// <summary>understand.yaml safety (Phase 4, 11 Dec 2026).</summary>
public sealed record SafetyConfig
{
    /// <summary>
    /// A 6b plan asks only when a step is risky (send, delete, close with unsaved work, risky keys,
    /// buy/submit words), once, before the first risky step; a plan of safe steps runs without the
    /// question. The ask band for unsure speech is unchanged. Off by default.
    /// </summary>
    public bool ConfirmRiskyOnly { get; init; }
}
