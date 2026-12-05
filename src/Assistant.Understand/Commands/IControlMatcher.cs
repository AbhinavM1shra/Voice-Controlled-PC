using Assistant.Contracts;

namespace Assistant.Understand.Commands;

public sealed record ControlScore(ControlInfo Control, double Score);

/// <summary>
/// Scores a spoken control name against the controls on screen. The command engine only sees
/// this interface, so a phonetic matcher (Double Metaphone) can be added or combined later
/// without touching the engine.
/// </summary>
public interface IControlMatcher
{
    /// <summary>Enabled controls, best first. Scores are 0 to 1.</summary>
    IReadOnlyList<ControlScore> Rank(string spoken, IReadOnlyList<ControlInfo> controls);
}
