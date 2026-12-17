using System.Windows;
using Assistant.Contracts;
using System.Windows.Threading;
using Assistant.Understand.Config;

namespace Assistant.Feedback;

/// <summary>What the panel needs from the session: the tracker, and Block 10 deleting a selected word.</summary>
/// <param name="Delete">The 🗑 button: on the session's worker, the tracker's <see cref="DocumentTracker.DeleteAsync"/> with Block 10 pressing Delete.</param>
public sealed record PanelOptions(DocumentTracker Tracker, FeedbackConfig Config, Func<WordRef, Task<PanelResult>> Delete);

/// <summary>
/// Feedback experiment 1, step 4 (15 Dec 2026): the feedback panel, on its own UI thread. A
/// topmost window that never takes focus (the app being dictated into keeps it), showing the last
/// dictations (feedback.recent_utterances) with each unsure word coloured. Clicking a word selects
/// it in the app (checked first); 🗑 deletes it through Block 10, ✗ and ✓ mark it.
/// </summary>
public sealed class FeedbackPanel : IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly TaskCompletionSource _closed;

    private FeedbackPanel(Dispatcher dispatcher, TaskCompletionSource closed)
    {
        _dispatcher = dispatcher;
        _closed = closed;
    }

    /// <summary>Opens the panel on a new UI thread; returns once it is on screen.</summary>
    public static Task<FeedbackPanel> StartAsync(PanelOptions options)
    {
        var started = new TaskCompletionSource<FeedbackPanel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var window = new PanelWindow(options);
                dispatcher.UnhandledException += (_, e) =>
                {
                    window.Say($"panel error: {e.Exception.Message}");
                    e.Handled = true; // the panel says so rather than take the console down
                };
                options.Tracker.Changed += () => dispatcher.BeginInvoke(window.Refresh);
                window.Show();
                window.Refresh();
                started.SetResult(new FeedbackPanel(dispatcher, closed));
                Dispatcher.Run();
            }
            catch (Exception e)
            {
                started.TrySetException(e);
            }
            finally
            {
                closed.TrySetResult();
            }
        })
        {
            IsBackground = true, // never keeps the console alive
            Name = "Assistant.Feedback panel",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_dispatcher.HasShutdownStarted) _dispatcher.InvokeShutdown();
        await _closed.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Round 3: shown while a word picked on the panel is still selected in the app. Whatever is dictated next is typed
    /// over it (17 Dec 2026: the next whole sentence replaced "14th").
    /// </summary>
    public const string SelectedHint = "Selected: say the right word, type it, or press Delete";

    /// <summary>The panel's line for a result.</summary>
    public static string Say(PanelResult result, string action, string word) => result switch
    {
        PanelResult.Done => $"{action} “{word}”",
        PanelResult.TextMoved => "text moved",
        PanelResult.NotFollowed => $"“{word}” is not followed in the app",
        PanelResult.Busy => "not now: Block 10 is typing, or the app is not in front",
        _ => "Delete did not go through",
    };

    /// <summary>Round 2, step 2: the tooltip line on a dictation shown in grey italics.</summary>
    public static string WouldDropTip(WouldDropReason why) => why switch
    {
        WouldDropReason.Noise => "grey: without --feedback this would be dropped as noise (one or two words heard very unsure)",
        _ => "grey: without --feedback this would be held back (heard too unsure to type)",
    };
}
