using System.Threading.Channels;
using System.Windows.Threading;
using VoicePc.Activation;
using VoicePc.Bar.Interop;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;

namespace VoicePc.Bar;

/// <summary>How the status is drawn.</summary>
public enum BarLook
{
    /// <summary>The classic strip across the top of the screen, docked or floating.</summary>
    Bar,

    /// <summary>The Voice Island (the default): a capsule at the top centre that grows for each state and shrinks back.</summary>
    Island,
}

/// <summary>How the bar looks and what its controls do.</summary>
public sealed record FeedbackBarOptions
{
    /// <summary>The island (default) or the classic strip. <see cref="Float"/> applies to the strip only.</summary>
    public BarLook Look { get; init; } = BarLook.Island;

    /// <summary>Start floating near the top centre instead of docked to the top edge.</summary>
    public bool Float { get; init; }

    /// <summary>Short sounds for listening on/off, errors and questions.</summary>
    public bool Earcons { get; init; } = true;

    /// <summary>Announce results, errors, questions and mode changes to screen readers (UI Automation notifications).</summary>
    public bool Announce { get; init; } = true;

    /// <summary>The talk key as users know it ("Right Shift"), for "Hold Right Shift and speak"; null when there is none (a replay).</summary>
    public string? TalkKeyName { get; init; } = "Right Shift";

    /// <summary>The mode shown until the first <see cref="RoutingModeChanged"/> arrives.</summary>
    public RecognitionMode StartMode { get; init; } = RecognitionMode.Command;

    /// <summary>Whether that mode follows focus ("default mode") until told otherwise.</summary>
    public bool FollowsFocus { get; init; } = true;

    /// <summary>
    /// Steps are only shown, not carried out: the PREVIEW badge shows from the start. Leave false when
    /// steps really run; a <see cref="PlanQueued"/> with <c>Preview: true</c> still turns it on.
    /// </summary>
    public bool Preview { get; init; }

    /// <summary>
    /// Layer 2's talk key and hands-free switch. The microphone button toggles hands-free on it, and an
    /// earcon pauses listening while it plays (half-duplex). Null: the microphone button only shows state.
    /// </summary>
    public ActivationController? Activation { get; init; }

    /// <summary>The stop button (shown only while something can be stopped). Called on a thread-pool thread. Null hides it.</summary>
    public Action? OnStop { get; init; }

    /// <summary>
    /// The island's Yes and No buttons on a question (<see cref="NoticeKind.Question"/>): true for yes.
    /// Give it the same path as a spoken "yes" or "no". Called on a thread-pool thread; the question is
    /// taken down at once. Null: no buttons, questions are answered by voice only.
    /// </summary>
    public Action<bool>? OnAnswer { get; init; }

    /// <summary>
    /// The mode chip, and the microphone button while asleep. Called with <see cref="ControlAction.CommandMode"/>,
    /// <see cref="ControlAction.DictationMode"/>, <see cref="ControlAction.AutoMode"/> (follow focus again) or
    /// <see cref="ControlAction.Wake"/>, on a thread-pool thread. Null: the chip only shows the mode.
    /// </summary>
    public Action<ControlAction>? OnModeRequested { get; init; }

    /// <summary>
    /// "What can I say": the phrases that work in a mode, opened by the ? button or by a
    /// <see cref="CommandRoute"/> for <c>help.what_can_i_say</c>. Called on the bar's UI thread when the
    /// panel opens or the mode changes: return quickly (a prepared list). Null hides the help button.
    /// </summary>
    public Func<RecognitionMode, IReadOnlyList<HelpSection>>? Help { get; init; }

    /// <summary>
    /// Make the process per-monitor DPI aware before the first window, so the bar is sharp and the
    /// docked strip has the right height. Ignored when the process has already chosen (a manifest).
    /// </summary>
    public bool PerMonitorDpi { get; init; } = true;
}

/// <summary>
/// The Layer 9 status bar, hosted in any .NET process (a console app is fine): it runs on its own WPF
/// UI thread, so the host needs no WPF of its own and the text shown never leaves the process except
/// through the bar itself (screen readers read it, as they read any window). Feed it every event of the
/// pipeline with <see cref="Post"/> or <see cref="PumpAsync"/>; its buttons call back through
/// <see cref="FeedbackBarOptions"/>. Everything it shows is decided by <see cref="FeedbackModel"/>.
/// </summary>
/// <example>
/// <code>
/// await using var bar = await FeedbackBar.StartAsync(new FeedbackBarOptions
/// {
///     Activation = activation,
///     OnStop = () => intents.Post("stop"),
///     OnModeRequested = action => intents.Post("set_mode", action),
/// });
/// _ = bar.PumpAsync(routing.Events);      // captions, transcripts, routes, modes, levels
/// bar.Post(new PlanQueued(...));          // and StepStarted / StepFinished / PlanFinished as steps run
/// await bar.Closed;                       // the user closed the bar
/// </code>
/// </example>
public sealed class FeedbackBar : IAsyncDisposable
{
    private readonly BarController controller;
    private readonly Dispatcher dispatcher;
    private readonly TaskCompletionSource closed;

    private FeedbackBar(BarController controller, Dispatcher dispatcher, TaskCompletionSource closed)
    {
        this.controller = controller;
        this.dispatcher = dispatcher;
        this.closed = closed;
    }

    /// <summary>Completes when the bar has closed (its close button, or <see cref="DisposeAsync"/>) and its UI thread has ended.</summary>
    public Task Closed => closed.Task;

    /// <summary>Opens the bar on a new UI thread; returns once it is on screen.</summary>
    public static Task<FeedbackBar> StartAsync(FeedbackBarOptions? options = null)
    {
        options ??= new FeedbackBarOptions();
        if (options.PerMonitorDpi)
        {
            Native.TryUsePerMonitorDpi();
        }
        var started = new TaskCompletionSource<FeedbackBar>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => RunUiThread(options, started, closed))
        {
            IsBackground = true, // never keeps the host alive; the app bar is released on exit regardless
            Name = "VoicePc.Bar UI",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task;
    }

    /// <summary>Shows one event (any thread; returns at once). Audio chunks are skipped.</summary>
    public void Post(SpeechEvent e)
    {
        if (e is UtteranceAudio || dispatcher.HasShutdownStarted)
        {
            return;
        }
        dispatcher.InvokeAsync(() => controller.Apply(e), DispatcherPriority.Normal);
    }

    /// <summary>
    /// Shows every event from a stream until it completes or the token is cancelled. Once the bar has
    /// closed, events are read and dropped, so the stream's writer is never held up.
    /// </summary>
    public async Task PumpAsync(ChannelReader<SpeechEvent> events, CancellationToken cancel = default)
    {
        try
        {
            await foreach (var e in events.ReadAllAsync(cancel).ConfigureAwait(false))
            {
                Post(e);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Post(new UserNotice(MonoClock.Now, NoticeKind.Error, $"Voice control stopped: {ex.Message}"));
        }
    }

    /// <summary>Closes the bar (giving the docked strip back to the desktop) and ends its UI thread.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!closed.Task.IsCompleted)
        {
            try
            {
                await dispatcher.InvokeAsync(controller.Close);
            }
            catch (TaskCanceledException)
            {
                // The dispatcher was already shutting down.
            }
        }
        await closed.Task.ConfigureAwait(false);
    }

    private static void RunUiThread(FeedbackBarOptions options, TaskCompletionSource<FeedbackBar> started, TaskCompletionSource closed)
    {
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var controller = new BarController(options, dispatcher);
            dispatcher.UnhandledException += (_, e) =>
            {
                controller.ReportCrash(e.Exception);
                e.Handled = true; // say so in the bar rather than take the host down
            };
            controller.Show();
            started.SetResult(new FeedbackBar(controller, dispatcher, closed));
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            started.TrySetException(ex);
        }
        finally
        {
            closed.TrySetResult();
        }
    }
}
