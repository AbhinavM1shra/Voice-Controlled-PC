using Assistant.Contracts;

namespace Assistant.Act.Platform;

/// <summary>
/// The last few snapshots a screen model made, by id, for <see cref="IScreenModel.Find"/>: Block 10
/// checks a queued intent against the app of the snapshot it was made from, after the focus watcher
/// or the next utterance has read the screen again. Thread-safe.
/// </summary>
public sealed class RecentSnapshots(int capacity = 16)
{
    private readonly Lock _lock = new();
    private readonly Queue<ScreenSnapshot> _recent = new();

    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    /// <summary>Remembers a snapshot (forgetting the oldest beyond <see cref="Capacity"/>) and returns it.</summary>
    public ScreenSnapshot Add(ScreenSnapshot snapshot)
    {
        lock (_lock)
        {
            _recent.Enqueue(snapshot);
            while (_recent.Count > Capacity) _recent.Dequeue();
        }
        return snapshot;
    }

    /// <summary>The newest remembered snapshot with this id, or null.</summary>
    public ScreenSnapshot? Find(int snapshotId)
    {
        lock (_lock) return _recent.LastOrDefault(s => s.SnapshotId == snapshotId);
    }
}
