using System.Diagnostics;

namespace Assistant.Contracts;

/// <summary>Part 1 boundary. Part 2 only ever sees this interface, never a microphone.</summary>
public interface ISpeechSource
{
    event Action<SpeechResult> OnFinal;
    event Action<SpeechPartial> OnPartial;
}

/// <summary>Part 3 boundary. Part 2 only ever sees this interface, never UI Automation.</summary>
public interface IScreenModel
{
    ScreenSnapshot Current { get; }
}

/// <summary>The shared app clock: milliseconds since the app started (monotonic).</summary>
public interface IClock
{
    long NowMs { get; }
}

public sealed class SystemClock : IClock
{
    private readonly Stopwatch _since = Stopwatch.StartNew();

    public long NowMs => _since.ElapsedMilliseconds;
}
