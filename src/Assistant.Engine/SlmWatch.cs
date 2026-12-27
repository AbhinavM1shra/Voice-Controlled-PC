using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Assistant.Understand.Assist;

namespace Assistant.Voice;

/// <summary>
/// Block 6b's model, watched from the voice console: one line when it starts or stops answering,
/// so "is the SLM working?" never needs a guess. Asks the server for its model list every few
/// seconds (cheap: GET /v1/models), up or down; the runtime itself only re-checks every
/// slm.availability_retry_s while down, and notices a stop only on a failed request. Each time
/// the model comes up it is asked a test question (<see cref="TestAsync"/>), so "answering" means
/// it really wrote an answer, not only that the server is there, and then a long warm-up
/// question, so the first screen read during speech is not the server's slow first one.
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

    /// <summary>The model has answered at least once.</summary>
    public bool HasAnswered { get; private set; }

    /// <summary>It answered the last time it was asked.</summary>
    public bool IsUp => _wasUp == true;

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
        NullAssist => "none (slm.enabled is false): Block 6b never asks",
        IDescribeAssist d => d.Describe(),
        var a => a.GetType().Name,
    };

    /// <summary>Waits up to <paramref name="wait"/> for the first check, then reports it.</summary>
    public async Task<bool> FirstCheckAsync(TimeSpan wait)
    {
        var up = _assist is OpenAiCompatibleAssist o ? await o.WaitForCheckAsync(wait).ConfigureAwait(false) : _assist.IsAvailable;
        _wasUp = up;
        HasAnswered |= up;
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
    /// Asks the model <see cref="TestQuestion"/> and says what it answered and how long it took,
    /// then sends the warm-up (<see cref="WarmUpQuestion"/>): 'test question "What is 2 + 3?"
    /// answered "5" in 193 ms; warm-up with a full screen's menu in 1444 ms'. Answered is the
    /// test question's: the warm-up is only a speed-up.
    /// </summary>
    public async Task<(bool Answered, string Line)> TestAsync(TimeSpan wait)
    {
        if (_assist is not OpenAiCompatibleAssist runtime) return (false, "no test question (no model)");
        var request = new SlmRequest("Answer with one number and nothing else.", TestQuestion, 1, "", "", [], SlmAsk.Prewarm);
        using var cts = new CancellationTokenSource(wait);
        string test;
        try
        {
            var reply = await runtime.CompleteAsync(request, cts.Token).ConfigureAwait(false);
            if (reply is null) return (false, $"the server is up, but the test question got no answer ({(runtime.LastError.Length > 0 ? runtime.LastError : "empty reply")})");
            test = $"test question \"{TestQuestion}\" answered \"{reply.Text.Trim()}\" in {reply.LatencyMs} ms";
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or JsonException or InvalidOperationException)
        {
            return (false, $"the server is up, but the test question got no answer ({Why(e, wait)})");
        }
        try
        {
            var warm = await runtime.CompleteAsync(new SlmRequest(WarmUpSystem, WarmUpQuestion, 1, "", "", [], SlmAsk.Prewarm), cts.Token).ConfigureAwait(false);
            return (true, warm is null
                ? $"{test}; the warm-up got no answer ({(runtime.LastError.Length > 0 ? runtime.LastError : "empty reply")}): the first new screen may be slow"
                : $"{test}; warm-up with a full screen's menu in {warm.LatencyMs} ms");
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or JsonException or InvalidOperationException)
        {
            return (true, $"{test}; the warm-up got no answer ({Why(e, wait)}): the first new screen may be slow");
        }

        static string Why(Exception e, TimeSpan wait) => e is OperationCanceledException ? string.Create(CultureInfo.InvariantCulture, $"none within {wait.TotalSeconds:0} s") : e.Message;
    }

    /// <summary>
    /// Block 6b warm-up, sent after the test question: a throwaway question as long as a full
    /// screen's menu (about 1500 tokens with the chat template; the longest real prompt is about
    /// 1150). A freshly started GPU server is slow on its first long question only. Measured
    /// 2026-12-09 on a second server: 1433 ms for a 1060-token menu it had never read, then
    /// 550-700 ms for each new one; after this warm-up, 653 ms for the first. Paid during an
    /// utterance, that first slow read put a VS Code screen's pick past slm.timeout_ms (1.5 s,
    /// slm_unavailable). Paid here, before anyone speaks. The text never changes, so asking it
    /// again (the slm command) comes from the server's prefix cache. Menu-shaped filler only:
    /// nothing from the user or the screen.
    /// </summary>
    public static readonly string WarmUpQuestion = WarmUpText();

    public const string WarmUpSystem =
        "You control a computer by voice. Reply with the number of the menu item the user asked for, and nothing else. " +
        "Reply 0 if the words are not a request to the computer.";

    /// <summary>Menu items in <see cref="WarmUpQuestion"/>: about ten tokens each.</summary>
    public const int WarmUpItems = 140;

    private static string WarmUpText()
    {
        string[] words = ["file", "edit", "view", "go", "run", "terminal", "help", "explorer", "search", "source", "control",
            "debug", "extensions", "panel", "editor", "tab", "close", "split", "toggle", "open", "settings", "accounts",
            "manage", "output", "problems", "ports", "comments", "outline", "timeline", "minimap", "breadcrumbs", "status", "bar"];
        var items = Enumerable.Range(1, WarmUpItems).Select(n =>
            $"{n}. click {words[n % words.Length]} {words[n * 7 % words.Length]} {words[n * 13 % words.Length]} {1000 + n * 37 % 9000}");
        return "MENU:\n" + string.Join('\n', items) + "\nHEARD: \"scroll down\"";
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
                    HasAnswered |= up;
                    Changed?.Invoke(up);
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
