using System.Collections.Concurrent;

namespace Assistant.Understand.Assist;

/// <summary>
/// Phase 1 (10 Dec 2026): how often each alias or repair rule in <see cref="SlmPlanner"/> and
/// <see cref="SlmTools"/> fires. Counting only: no rule changes what it does. The planner bench
/// prints the counts, so a rule can be retired once tool-guided decoding (or a later change)
/// makes it go quiet for a full bench and a week of field runs.
/// </summary>
public static class SlmRepairs
{
    private static readonly ConcurrentDictionary<string, int> Counts = new(StringComparer.Ordinal);

    /// <summary>Fires on every hit; the voice console can log it.</summary>
    public static event Action<string>? Fired;

    public static void Hit(string rule)
    {
        Counts.AddOrUpdate(rule, 1, (_, n) => n + 1);
        Fired?.Invoke(rule);
    }

    public static int Total => Counts.Values.Sum();

    public static IReadOnlyDictionary<string, int> Snapshot() => new Dictionary<string, int>(Counts, StringComparer.Ordinal);

    public static void Reset() => Counts.Clear();
}
