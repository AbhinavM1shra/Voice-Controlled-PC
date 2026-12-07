using Assistant.Contracts;

namespace Assistant.Understand.Config;

public sealed record Thresholds(
    double Confident,
    double ControlAccept,
    double ClarifyWithin,
    double ClarifyFloor,
    double PartialNameFactor,
    double SelfCorrectionMinConf,
    double PhoneticScore);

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
    public int TimeoutMs { get; init; } = 3000;
    public int AvailabilityRetryS { get; init; } = 60;
    public double MinConfidence { get; init; } = 0.6;
    public IReadOnlySet<string> EscalateReasons { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> ActionWords { get; init; } = new HashSet<string>();
    public double ControlWordSimilarity { get; init; } = 0.6;
    public int MaxControls { get; init; } = 50;
    public int MaxSteps { get; init; } = 3;
    /// <summary>The model's own confidence needed to act on a pick; below it, a silent kind none.</summary>
    public double MinAnswerConfidence { get; init; } = 0.6;
    /// <summary>Command ids (commands.yaml) never put on the menu: the model must not guess these.</summary>
    public IReadOnlySet<string> MenuExclude { get; init; } = new HashSet<string>();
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
