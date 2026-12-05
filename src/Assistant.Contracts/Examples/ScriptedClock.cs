namespace Assistant.Contracts.Examples;

/// <summary>
/// A clock that returns the readings it was given, in order, then keeps repeating the last.
/// Replaying an example uses it to supply the t_ms values the example recorded.
/// </summary>
public sealed class ScriptedClock(params long[] readings) : IClock
{
    private readonly Queue<long> _readings = new(readings.Length == 0 ? [0L] : readings);

    public long NowMs => _readings.Count > 1 ? _readings.Dequeue() : _readings.Peek();
}
