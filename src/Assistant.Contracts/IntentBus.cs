using System.Threading.Channels;

namespace Assistant.Contracts;

/// <summary>
/// Block 8, the intent bus: the one door to Block 9. Every source (Part 2's Blocks 6, 6b and 7,
/// the recovery commands, later keys, switches and gestures) publishes its intents here, and only
/// the bus hands them to Block 9, one at a time, in the order they were published. Yes and no to
/// Block 9's question go through the same channel, so they keep their place in line too.
/// <para>
/// It owns the intent_id counter: Part 2 draws from <see cref="NextId"/>, an intent with no id
/// yet (0) gets the next one, and an id already published is dropped with
/// <see cref="ActionErrors.DuplicateIntentId"/>. Observers (trace, console, later the status bar)
/// see each intent as it goes to Block 9 and every action.result.
/// </para>
/// <para>
/// It is not a work queue: handing an intent to Block 9 never waits for its action, so Block 10's
/// queue still runs the actions and "stop" still skips that queue. In memory only, keeping no
/// words; no priorities between sources and no transport between processes.
/// </para>
/// </summary>
public sealed class IntentBus : IDisposable
{
    /// <summary>How many recent intent_ids the duplicate check remembers.</summary>
    public const int RecentIds = 4096;

    private readonly IIntentRunner _runner;
    private readonly IClock _clock;
    private readonly Channel<Item> _channel = Channel.CreateUnbounded<Item>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _lock = new();
    private readonly HashSet<int> _seen = [];
    private readonly Queue<int> _seenOrder = new();
    private readonly Task _reader;
    private int _next = 1;

    /// <param name="runner">Block 9 and Block 10: the executor.</param>
    public IntentBus(IIntentRunner runner, IClock clock)
    {
        _runner = runner;
        _clock = clock;
        _runner.ResultReady += Forward;
        _reader = Task.Run(ReadAsync);
    }

    /// <summary>Each intent as Block 8 hands it to Block 9 (a duplicate too, before its dropped result).</summary>
    /// <remarks>Observers run on Block 8's and Block 10's threads: keep them short. One that throws is skipped.</remarks>
    public event Action<Intent>? IntentPublished;

    /// <summary>Every action.result: Block 10's (needs_confirm, expiry, rejection and cancellation included) and Block 8's own.</summary>
    public event Action<ActionResult>? ResultPublished;

    /// <summary>The intent Block 9 is asking about, if any.</summary>
    public Intent? Pending => _runner.Pending;

    /// <summary>The next intent_id. Every source draws from this one counter.</summary>
    public int NextId()
    {
        lock (_lock) return _next++;
    }

    /// <summary>
    /// Puts the intent in line for Block 9. An id of 0 is replaced by the next one. Completes with
    /// the intent's action.result: at once for dropped, needs_confirm and stop, after Block 10's
    /// queue reaches it otherwise. Never throws.
    /// </summary>
    public async Task<ActionResult> Publish(Intent intent)
    {
        Item item;
        lock (_lock)
        {
            if (intent.IntentId <= 0) intent = intent with { IntentId = _next++ };
            else if (intent.IntentId >= _next) _next = intent.IntentId + 1; // ids stay unique whoever counted them
            item = new Item(intent);
            if (!_channel.Writer.TryWrite(item)) return Made(intent, ActionStatus.Cancelled, null);
        }
        return await (await item.Handed.Task.ConfigureAwait(false))!.ConfigureAwait(false);
    }

    /// <summary>The user said yes: runs Block 9's pending intent. Null when nothing is waiting (or it expired).</summary>
    public async Task<ActionResult?> Confirm() => await Answer(yes: true).ConfigureAwait(false);

    /// <summary>The user said no: drops Block 9's pending intent. Null when nothing is waiting.</summary>
    public async Task<ActionResult?> Reject() => await Answer(yes: false).ConfigureAwait(false);

    /// <summary>17 Dec 2026: an unclear answer: Block 9's question gets its whole time again. False when nothing is waiting.</summary>
    public bool AskAgain() => _runner.AskAgain();

    /// <summary>27 Dec 2026: what runs has done its work, and nothing waits behind it: a stop would stop nothing.</summary>
    public bool HasActed => _runner.HasActed;

    /// <summary>Stops taking intents; the ones already in line still go to Block 9.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (!_channel.Writer.TryComplete()) return;
        }
        try
        {
            _reader.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
        }
        _runner.ResultReady -= Forward;
    }

    private async Task<ActionResult?> Answer(bool yes)
    {
        var item = new Item(null, yes);
        lock (_lock)
        {
            if (!_channel.Writer.TryWrite(item)) return null;
        }
        return await item.Handed.Task.ConfigureAwait(false) is { } handed ? await handed.ConfigureAwait(false) : null;
    }

    private async Task ReadAsync()
    {
        await foreach (var item in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            item.Handed.TrySetResult(Hand(item));
        }
    }

    /// <summary>The only place anything reaches Block 9. Returns at once: the action runs on Block 10's queue.</summary>
    private Task<ActionResult>? Hand(Item item)
    {
        try
        {
            if (item.Intent is not { } intent)
            {
                return item.Yes ? _runner.Confirm() : _runner.Reject() is { } rejected ? Task.FromResult(rejected) : null;
            }
            Notify(IntentPublished, intent);
            return Remember(intent.IntentId)
                ? _runner.Run(intent)
                : Task.FromResult(Publish(Made(intent, ActionStatus.Dropped, ActionErrors.DuplicateIntentId)));
        }
        catch (Exception)
        {
            return item.Intent is { } failed ? Task.FromResult(Publish(Made(failed, ActionStatus.Failed, ActionErrors.Exception))) : null;
        }
    }

    /// <summary>False when the id was published already (within the last <see cref="RecentIds"/>). Reader only.</summary>
    private bool Remember(int intentId)
    {
        if (!_seen.Add(intentId)) return false;
        _seenOrder.Enqueue(intentId);
        if (_seenOrder.Count > RecentIds) _seen.Remove(_seenOrder.Dequeue());
        return true;
    }

    private ActionResult Made(Intent intent, ActionStatus status, string? error) => new()
    {
        TMs = _clock.NowMs,
        IntentId = intent.IntentId,
        UtteranceId = intent.UtteranceId,
        SnapshotId = intent.SnapshotId,
        Action = intent.Action,
        Target = intent.Target,
        Status = status,
        Verified = null,
        Method = ExecMethod.None,
        StateBefore = null,
        StateAfter = null,
        Error = error,
        Sensitive = false,
        Say = null,
        Undo = null,
        ExecMs = 0,
        VerifyMs = 0,
    };

    private ActionResult Publish(ActionResult result)
    {
        Notify(ResultPublished, result);
        return result;
    }

    private void Forward(ActionResult result) => Notify(ResultPublished, result);

    private static void Notify<T>(Action<T>? observers, T message)
    {
        foreach (var observer in observers?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<T>)observer)(message);
            }
            catch (Exception)
            {
                // An observer must not break Block 8.
            }
        }
    }

    /// <summary>An intent, or a yes or no (Intent null).</summary>
    private sealed class Item(Intent? intent, bool yes = false)
    {
        public Intent? Intent { get; } = intent;
        public bool Yes { get; } = yes;
        public TaskCompletionSource<Task<ActionResult>?> Handed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
