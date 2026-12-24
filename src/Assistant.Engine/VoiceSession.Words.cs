using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Understand.Dictation;

namespace Assistant.Voice;

/// <summary>What a program's own panel with the dictated words needs of the session (stage 6 of the new UI): <see cref="DictatedText"/>.</summary>
public sealed partial class VoiceSession : IWordHands
{
    /// <summary>What was dictated, for a program that shows it; null: nobody does.</summary>
    internal DictatedText? Dictated { get; init; }

    /// <summary>What the user dictated into another app. Not a password, and nothing that is typed into a window of our own.</summary>
    private bool ShowsWords(Intent intent, ScreenSnapshot snapshot) =>
        intent is { Kind: IntentKind.Dictation, Action: IntentAction.TypeText } && snapshot.FocusedField?.IsPassword != true
        && _windows.Platform.Windows is var windows && windows.ProcessIdOf(windows.Foreground()) != Environment.ProcessId;

    bool IWordHands.IsAsleep => _mode.Current == Mode.Sleep;

    bool IWordHands.IsPaused => _mode.Current == Mode.Sleep || !Options.Act || Practice is not null || _bus.Pending is not null;

    bool IWordHands.Learns => _corrections is not null;

    Task<T> IWordHands.InTurnAsync<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(async () =>
        {
            try
            {
                done.SetResult(await work().ConfigureAwait(false));
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        })) done.SetException(new InvalidOperationException("The session has ended."));
        return done.Task;
    }

    async Task<bool> IWordHands.TypeOverAsync(TypeOver what, CancellationToken cancel)
    {
        if (!Options.Act || OnOwnConsole() is not null) return false;
        var fixes = new JsonObject { ["intent_id"] = what.IntentId, ["longer"] = what.Longer, ["last_char"] = what.LastChar?.ToString() ?? "", ["window"] = (long)what.Window, ["over"] = what.Over, ["tail"] = what.Tail };
        var type = Pressed(IntentAction.TypeText, new JsonObject { ["text"] = what.Text, ["over_selection"] = true, [TypeTextHandler.FixesArg] = fixes },
            Volatile.Read(ref _lastUtteranceId), Volatile.Read(ref _lastSnapshotId), _clock.NowMs);
        Print("");
        Print("  (the panel with the dictated words: a word is changed)");
        Interlocked.Increment(ref _acting);
        try
        {
            var result = await _bus.Publish(type).ConfigureAwait(false);
            Settle(result);
            Report(result);
            return result.Status == ActionStatus.Done;
        }
        finally
        {
            Interlocked.Decrement(ref _acting);
        }
    }

    Task IWordHands.EndWatchAsync() => _corrections is { } watch ? Task.WhenAny(watch.FinishAsync(), Task.Delay(TimeSpan.FromSeconds(2))) : Task.CompletedTask;

    void IWordHands.WatchAgain(string standing) => _ = _corrections?.Typed(standing);

    (IReadOnlyList<Correction> Noted, bool Learnt) IWordHands.Teach(string before, string after) => WordLessons.Teach(Pairs, _data.Formatting.User, before, after);

    void IWordHands.Unteach(IReadOnlyList<Correction> noted) => WordLessons.Unteach(Pairs, _data.Formatting.User, noted);

    void IWordHands.Tell(string from, string to, bool learnt, bool canUndo)
    {
        if (learnt) Print("  (learnt a word from your corrections: \"vocabulary\" lists them)");
        _bar?.Fact(now => new Bar.WordFixed(now, from, to, learnt) { CanUndo = canUndo });
    }
}
