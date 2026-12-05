using Assistant.Contracts;

namespace Assistant.Understand.Config;

public sealed record Thresholds(
    double Confident,
    double ControlAccept,
    double ClarifyWithin,
    double ClarifyFloor,
    double PartialNameFactor,
    double SelfCorrectionMinConf);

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

public sealed record DictationStyleRules(DictationStyle Default, AppSet Clean, AppSet Verbatim);

/// <param name="Tokens">The marker split into normalised words ("i mean" -> [i, mean]).</param>
public sealed record CorrectionMarker(IReadOnlyList<string> Tokens, double Conf);

/// <summary>Everything in data/understand.yaml, validated.</summary>
public sealed record UnderstandConfig
{
    public required Thresholds Thresholds { get; init; }
    public required string EscapeWord { get; init; }
    public required IReadOnlySet<string> DeicticWords { get; init; }
    public required int MaxRepeatWordLength { get; init; }
    public required int MaxFragmentLength { get; init; }
    public required DictationStyleRules DictationStyle { get; init; }
    public required IReadOnlySet<string> Fillers { get; init; }
    public required bool ProtectNumbers { get; init; }
    public required bool ProtectProperNouns { get; init; }
    public required IReadOnlySet<string> Negations { get; init; }
    public required IReadOnlyList<CorrectionMarker> CorrectionMarkers { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlySet<string>> ClosedClasses { get; init; }
    /// <summary>Class membership by shape (digits, clock times), matched on <see cref="Text.TextNorm.ClassToken"/>.</summary>
    public required IReadOnlyDictionary<string, System.Text.RegularExpressions.Regex> ClosedClassPatterns { get; init; }
    public required string NumberedMarker { get; init; }
    public required string BulletMarker { get; init; }
}
