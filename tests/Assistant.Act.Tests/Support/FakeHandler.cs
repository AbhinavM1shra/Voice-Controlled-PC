using System.Collections.Concurrent;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Safety;
using Assistant.Contracts;

namespace Assistant.Act.Tests.Support;

/// <summary>A handler whose behaviour the test supplies; records every call.</summary>
public sealed class FakeHandler(Func<ActContext, CancellationToken, Task<ActOutcome>>? run = null) : IActionHandler
{
    private readonly Func<ActContext, CancellationToken, Task<ActOutcome>> _run =
        run ?? ((_, _) => Task.FromResult(ActOutcome.Done(ExecMethod.UiAutomation, Say.Name(SayKeys.InvokeDone, "x"), verified: true)));

    public ConcurrentQueue<Intent> Calls { get; } = new();

    public async Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel)
    {
        Calls.Enqueue(context.Intent);
        return await _run(context, cancel);
    }
}

/// <summary>Builds an executor for tests: a temp log file, every result collected.</summary>
public sealed class TestExecutor : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "act-tests-" + Guid.NewGuid().ToString("N"));

    public TestExecutor(
        IReadOnlyDictionary<IntentAction, IActionHandler> handlers,
        SafetyOptions? safety = null,
        ExecutorOptions? options = null,
        TimeProvider? time = null,
        IScreenModel? screen = null)
    {
        LogPath = Path.Combine(_dir, "act-log.jsonl");
        Executor = new Executor(
            new SafetyGate(safety),
            handlers,
            screen ?? new StaticScreen(Screens.Outlook()),
            new CountingClock(),
            (options ?? new ExecutorOptions()) with { LogPath = LogPath },
            time);
        Executor.ResultReady += r => Results.Enqueue(r);
    }

    /// <summary>Internal handlers plus the given ones.</summary>
    public static Dictionary<IntentAction, IActionHandler> With(params (IntentAction Action, IActionHandler Handler)[] extra)
    {
        var handlers = HandlerSet.Internal();
        foreach (var (action, handler) in extra) handlers[action] = handler;
        return handlers;
    }

    public Executor Executor { get; }

    public string LogPath { get; }

    public ConcurrentQueue<ActionResult> Results { get; } = new();

    public IReadOnlyList<string> LogLines => File.Exists(LogPath) ? File.ReadAllLines(LogPath) : [];

    public void Dispose()
    {
        Executor.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
