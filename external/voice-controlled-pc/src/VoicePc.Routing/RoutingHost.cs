using System.Threading.Channels;
using VoicePc.Activation;
using VoicePc.Routing.Grammar;
using VoicePc.Speech;
using VoicePc.Tracing;

namespace VoicePc.Routing;

/// <summary>
/// Runs Layer 4 on Layer 3's event stream: every event is passed through, and each
/// <see cref="TranscriptFinal"/> is followed by its routing decisions (<see cref="RouteEvent"/>s) and
/// any mode change. Focus reports (later from Layer 6), Esc and mode requests from the UI are queued
/// into the same loop, so the router's state is only ever touched by one thread.
/// </summary>
public sealed class RoutingHost : IAsyncDisposable
{
    private readonly ChannelReader<SpeechEvent> input;
    private readonly ActivationController? activation;
    private readonly JsonlTrace? trace;
    private readonly bool useEventTime;
    private readonly Channel<object> inbox = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<SpeechEvent> output = Channel.CreateUnbounded<SpeechEvent>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? loop;
    private volatile int mode;

    /// <param name="input">Layer 3's events (<c>RecognitionHost.Events</c>).</param>
    /// <param name="activation">Layer 2's controls: the router sets the mode (endpoint pause), hands-free listening and cancels.</param>
    /// <param name="grammar">The phrases to route with: <see cref="Grammar.CommandsYaml.CreateGrammar"/> on a commands.yaml.</param>
    /// <param name="useEventTime">Stamp decisions with the transcript's time instead of the clock (fast WAV replay).</param>
    public RoutingHost(ChannelReader<SpeechEvent> input, ActivationController? activation, PhraseGrammar grammar, RoutingOptions? options = null,
        JsonlTrace? trace = null, bool useEventTime = false)
    {
        this.input = input;
        this.activation = activation;
        this.trace = trace;
        this.useEventTime = useEventTime;
        Options = options ?? new RoutingOptions();
        var modes = new ModeManager(activation, Options.StartMode, Options.FollowFocus, Options.Spelling);
        Router = new Router(grammar, modes, Options);
        mode = (int)modes.Mode;
    }

    public RoutingOptions Options { get; }

    /// <summary>The router (its grammar's slot vocabularies can be set from any thread).</summary>
    public Router Router { get; }

    /// <summary>Layer 3's events passed through, plus routing decisions and mode changes. Read it continuously.</summary>
    public ChannelReader<SpeechEvent> Events => output.Reader;

    public Task Completion => completion.Task;

    /// <summary>The current mode (a snapshot; changes arrive as <see cref="RoutingModeChanged"/>).</summary>
    public RecognitionMode Mode => (RecognitionMode)mode;

    public void Start()
    {
        if (loop is not null)
        {
            throw new InvalidOperationException("Already started.");
        }
        loop = Task.Run(RunAsync);
        _ = Task.Run(PumpAsync);
    }

    /// <summary>Focus moved (thread-safe). In Auto policy a text field switches to Dictation, anything else to Command.</summary>
    public void ReportFocus(FocusInfo focus) => inbox.Writer.TryWrite(new FocusChanged(MonoClock.Now, focus));

    /// <summary>Esc: cancel the utterance in progress and announce a stop (thread-safe).</summary>
    public void RequestStop() => inbox.Writer.TryWrite(new StopRequest(MonoClock.Now));

    /// <summary>Carries out a control action as if it had been spoken (keyboard shortcuts, the status bar).</summary>
    public void Request(ControlAction action) => inbox.Writer.TryWrite(new ActionRequest(MonoClock.Now, action));

    public async ValueTask DisposeAsync()
    {
        if (loop is null)
        {
            output.Writer.TryComplete();
            completion.TrySetResult();
            return;
        }
        await completion.Task.ConfigureAwait(false);
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var e in input.ReadAllAsync().ConfigureAwait(false))
            {
                await inbox.Writer.WriteAsync(e).ConfigureAwait(false);
            }
        }
        finally
        {
            inbox.Writer.TryComplete();
        }
    }

    private async Task RunAsync()
    {
        try
        {
            PublishAll(Router.Modes.Initialize(MonoClock.Now));
            await foreach (var item in inbox.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                switch (item)
                {
                    case TranscriptFinal final:
                        Forward(final);
                        var time = useEventTime ? final.Time : MonoClock.Now;
                        var routed = Router.Route(final, time);
                        PublishAll(routed);
                        // Closes the batch, so a reader knows every part of a chain has arrived.
                        Publish(new UtteranceRouted(time, final.Segment.Id, final.Transcript.Text, routed.OfType<RouteEvent>().ToArray()));
                        break;
                    case FocusChanged focus:
                        Publish(focus);
                        PublishAll(Router.Modes.OnFocus(focus.Focus, focus.Time));
                        break;
                    case StopRequest stop:
                        activation?.CancelUtterance(stop.Time);
                        PublishAll(Router.Stop(stop.Time));
                        break;
                    case ActionRequest request:
                        PublishAll(Router.Modes.Apply(request.Action, request.Time));
                        break;
                    case SpeechEvent e:
                        Forward(e);
                        break;
                }
                mode = (int)Router.Modes.Mode;
            }
        }
        catch (Exception ex)
        {
            output.Writer.TryWrite(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Stopped, null, null, $"Router error: {ex.Message}")));
        }
        finally
        {
            output.Writer.TryComplete();
            completion.TrySetResult();
        }
    }

    /// <summary>Passes an upstream event on (already traced upstream).</summary>
    private void Forward(SpeechEvent e) => output.Writer.TryWrite(e);

    private void Publish(SpeechEvent e)
    {
        output.Writer.TryWrite(e);
        trace?.Write(e);
    }

    private void PublishAll(IReadOnlyList<SpeechEvent> events)
    {
        foreach (var e in events)
        {
            Publish(e);
        }
    }

    private sealed record StopRequest(TimeSpan Time);

    private sealed record ActionRequest(TimeSpan Time, ControlAction Action);
}
