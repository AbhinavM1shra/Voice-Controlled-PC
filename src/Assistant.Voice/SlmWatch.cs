using System.Diagnostics;
using System.Text.Json;
using Assistant.Understand.Assist;

namespace Assistant.Voice;

/// <summary>
/// Block 6b's model, watched from the voice console: one line when it starts or stops answering,
/// so "is the SLM working?" never needs a guess. Asks the server for its model list every few
/// seconds (cheap: GET /v1/models), up or down; the runtime itself only re-checks every
/// slm.availability_retry_s while down, and notices a stop only on a failed request. Each time
/// the model comes up it is asked a test question (<see cref="TestAsync"/>), so "answering" means
/// it really wrote an answer, not only that the server is there.
/// </summary>
public sealed class SlmWatch : IAsyncDisposable
{
    /// <summary>The test question: nothing from the user, nothing from the screen.</summary>
    public const string TestQuestion = "What is 2 + 3?";

    private readonly ILanguageAssist _assist;
    private readonly Action<string> _print;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private bool? _wasUp;

    public SlmWatch(ILanguageAssist assist, Action<string> print)
    {
        _assist = assist;
        _print = print;
    }

    /// <summary>"OpenVINO Model Server, model ..., available, endpoint ..." or why there is none.</summary>
    public string Status() => _assist switch
    {
        NullAssist => "none (slm.enabled is false or slm.runtime is none): Block 6b never asks",
        IDescribeAssist d => d.Describe(),
        var a => a.GetType().Name,
    };

    /// <summary>Waits up to <paramref name="wait"/> for the first check, then reports it.</summary>
    public async Task<bool> FirstCheckAsync(TimeSpan wait)
    {
        var up = _assist is OpenAiCompatibleAssist o ? await o.WaitForCheckAsync(wait).ConfigureAwait(false) : _assist.IsAvailable;
        _wasUp = up;
        return up;
    }

    /// <summary>
    /// Checks every <paramref name="every"/> until the model answers (true), or until
    /// <paramref name="max"/> has passed or <paramref name="givenUp"/> has completed (false).
    /// </summary>
    public async Task<bool> WaitUntilUpAsync(TimeSpan every, TimeSpan max, Task? givenUp = null)
    {
        if (_assist is not OpenAiCompatibleAssist runtime) return _assist.IsAvailable;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < max && givenUp is not { IsCompleted: true })
        {
            runtime.BeginCheck();
            if (await runtime.WaitForCheckAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
            {
                _wasUp = true;
                return true;
            }
            await Task.WhenAny(Task.Delay(every), givenUp ?? Task.Delay(Timeout.Infinite)).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>
    /// Asks the model <see cref="TestQuestion"/> and says what it answered and how long it took:
    /// 'test question "What is 2 + 3?" answered "5" in 640 ms'. The first answer after a start is
    /// the slowest (the GPU readies itself); Block 6b's own picks then take about 40-700 ms.
    /// </summary>
    public async Task<(bool Answered, string Line)> TestAsync(TimeSpan wait)
    {
        if (_assist is not OpenAiCompatibleAssist runtime) return (false, "no test question (no model)");
        var request = new SlmRequest("Answer with one number and nothing else.", TestQuestion, 1, "", "", [], SlmAsk.Prewarm);
        using var cts = new CancellationTokenSource(wait);
        try
        {
            var reply = await runtime.CompleteAsync(request, cts.Token).ConfigureAwait(false);
            return reply is null
                ? (false, $"the server is up, but the test question got no answer ({(runtime.LastError.Length > 0 ? runtime.LastError : "empty reply")})")
                : (true, $"test question \"{TestQuestion}\" answered \"{reply.Text.Trim()}\" in {reply.LatencyMs} ms");
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or JsonException or InvalidOperationException)
        {
            return (false, $"the server is up, but the test question got no answer ({(e is OperationCanceledException ? $"none within {wait.TotalSeconds:0} s" : e.Message)})");
        }
    }

    public void Start(TimeSpan every)
    {
        if (_assist is not OpenAiCompatibleAssist runtime) return;
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(every);
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                {
                    runtime.BeginCheck();
                    var up = await runtime.WaitForCheckAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    if (up == _wasUp) continue;
                    _wasUp = up;
                    _print(up
                        ? $"  (Block 6b: the model answers now: {runtime.Model}; {(await TestAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false)).Line})"
                        : $"  (Block 6b: the model stopped answering ({runtime.LastError}); grammar only until it is back)");
                }
            }
            catch (OperationCanceledException)
            {
                // stopped
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null) await _loop.ConfigureAwait(false);
        _stop.Dispose();
    }
}
