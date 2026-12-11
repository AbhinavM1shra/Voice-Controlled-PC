using Assistant.Understand.Assist;

namespace Assistant.Voice;

/// <summary>
/// Block 6b's model, watched from the voice console: one line when it starts or stops answering,
/// so "is the SLM working?" never needs a guess. Asks the server for its model list every few
/// seconds (cheap: GET /v1/models), up or down; the runtime itself only re-checks every
/// slm.availability_retry_s while down, and notices a stop only on a failed request.
/// </summary>
public sealed class SlmWatch : IAsyncDisposable
{
    private readonly ILanguageAssist _assist;
    private readonly Action<string> _print;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private bool? _wasUp;

    /// <summary>The model started (true) or stopped (false) answering: for the bar.</summary>
    public event Action<bool>? Changed;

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
                    Changed?.Invoke(up);
                    _print(up
                        ? $"  (Block 6b: the model is answering now: {runtime.Model})"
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
