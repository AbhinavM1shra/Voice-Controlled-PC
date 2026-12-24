using Assistant.Act.Execution;
using Assistant.Act.Platform;

namespace Assistant.Voice;

/// <summary>The text field a dictation went into.</summary>
public interface IWatchedField
{
    /// <summary>All of its text; null when it cannot be read, is gone, or is too long to read quickly.</summary>
    string? Text();

    /// <summary>It still has the keyboard.</summary>
    bool HasFocus();
}

/// <summary>
/// Learn from corrections (20 Dec 2026, understand.yaml dictation.learn_corrections; idea from Hex): reads
/// the field just after a dictation, and again once the user has stopped editing it, and hands both to
/// <c>learn</c>. It reads only after a key was pressed and a pause, and stops when the field loses the
/// keyboard, nothing is typed for a while, the user speaks again, or after five minutes. The texts stay
/// in memory and are dropped after the comparison.
/// </summary>
/// <param name="focused">The field with the keyboard, or null when it must not be watched (a password).</param>
/// <param name="learn">Gets the field after the dictation, the dictated text, and the field after the edits.</param>
public sealed class CorrectionWatch(Func<IWatchedField?> focused, Action<string, string, string> learn) : IDisposable
{
    public TimeSpan Landing { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(800);
    public TimeSpan Idle { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan Longest { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan Tick { get; init; } = TimeSpan.FromMilliseconds(250);

    private readonly Lock _lock = new();
    private CancellationTokenSource? _current;
    private Task _following = Task.CompletedTask;
    private long _lastKey;

    /// <summary>A physical key went down. Called on the keyboard hook's thread: only notes the time.</summary>
    public void OnKey() => Volatile.Write(ref _lastKey, Environment.TickCount64);

    /// <summary>The user speaks again: the last dictation is compared now, before new text arrives.</summary>
    public void Finish()
    {
        lock (_lock) _current?.Cancel();
    }

    /// <summary>The same, and done when it has been compared.</summary>
    public Task FinishAsync()
    {
        lock (_lock)
        {
            _current?.Cancel();
            return _following;
        }
    }

    /// <summary>A dictation went in. Returns at once; the task is for tests.</summary>
    public Task Typed(string text)
    {
        var stop = new CancellationTokenSource();
        lock (_lock)
        {
            _current?.Cancel();
            _current = stop;
            return _following = Task.Run(() => FollowAsync(text.Trim(), stop.Token));
        }
    }

    private async Task FollowAsync(string inserted, CancellationToken stop)
    {
        try
        {
            if (inserted.Length == 0 || focused() is not { } field) return;
            var started = Environment.TickCount64;
            string? before;
            while ((before = field.Text()) is null || !before.Contains(inserted, StringComparison.Ordinal))
            {
                if (before is null || stop.IsCancellationRequested || Since(started) > Landing) return; // it cannot be seen there
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            }

            var landed = Environment.TickCount64;
            var read = landed;
            var latest = before;
            while (true)
            {
                await Task.Delay(Tick, stop).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
                var key = Volatile.Read(ref _lastKey);
                var edited = key > read;
                var ending = stop.IsCancellationRequested || Since(started) > Longest || Since(Math.Max(key, landed)) > Idle || !field.HasFocus();
                if (edited && (ending || Since(key) >= Pause))
                {
                    read = Environment.TickCount64;
                    // Empty: the message was sent. What was read before that still counts.
                    if (field.Text() is { } now && !string.IsNullOrWhiteSpace(now)) latest = now;
                    else ending = true;
                }
                if (ending) break;
            }
            if (latest != before) learn(before, inserted, latest);
        }
        catch (Exception e) when (e is ActException or InvalidOperationException or TimeoutException or System.Runtime.InteropServices.ExternalException)
        {
            // The app or the field went away: nothing to learn.
        }
    }

    private static TimeSpan Since(long tick) => TimeSpan.FromMilliseconds(Environment.TickCount64 - tick);

    public void Dispose() => Finish();
}

/// <summary>The field with the keyboard, through UI Automation.</summary>
internal sealed class UiaWatchedField(IUiTree tree, IUiElement element) : IWatchedField
{
    /// <summary>Longer texts are not read: a whole book takes too long to fetch, and to compare.</summary>
    private const int MaxChars = 50_000;

    public static IWatchedField? Focused(IUiTree tree) =>
        tree.FocusedElement() is { IsPassword: false } element ? new UiaWatchedField(tree, element) : null;

    public string? Text() => element.ReadText(MaxChars + 1) is { } text && text.Length <= MaxChars ? text : null;

    public bool HasFocus() => tree.FocusedElement() is { } now && now.SameAs(element);
}
