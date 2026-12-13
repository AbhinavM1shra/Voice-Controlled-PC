using System.Collections.Concurrent;
using System.Threading.Channels;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Speech;
using VoicePc.Tracing;

namespace VoicePc.Activation;

/// <summary>
/// Runs Layers 1–2 as the architecture doc's process model describes: the capture thread only queues
/// packets; one pipeline thread does conversion, VAD and endpointing; events go out on a
/// <see cref="Channel{T}"/> for the orchestrator and Layer 3.
/// </summary>
public sealed class ListeningHost : IAsyncDisposable
{
    private readonly IAudioSource source;
    private readonly ListeningPipeline pipeline;
    private readonly JsonlTrace? trace;
    private readonly BlockingCollection<CapturePacket> packets;
    private readonly Channel<SpeechEvent> events = Channel.CreateUnbounded<SpeechEvent>(
        new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? worker;
    private int droppedSinceReport;
    private volatile bool markNextDiscontinuity;

    /// <param name="source">The microphone (or a WAV replay).</param>
    /// <param name="vad">The frame VAD; the host disposes it.</param>
    /// <param name="activation">Gate controls shared with the talk-key hook and Layer 4.</param>
    /// <param name="trace">Optional JSONL trace of events (no audio).</param>
    public ListeningHost(IAudioSource source, IFrameVad vad, ActivationController activation,
        ListeningOptions? options = null, JsonlTrace? trace = null)
    {
        this.source = source;
        this.trace = trace;
        // About 4 s of 20 ms packets; the pipeline normally keeps up with room to spare.
        packets = new BlockingCollection<CapturePacket>(new ConcurrentQueue<CapturePacket>(), 200);
        pipeline = new ListeningPipeline(vad, activation, Publish, options);
        source.PacketCaptured += OnPacket;
        source.StatusChanged += OnStatus;
        source.Completed += OnSourceCompleted;
    }

    /// <summary>Layer 2's output, in order. Read it continuously: the channel is unbounded.</summary>
    public ChannelReader<SpeechEvent> Events => events.Reader;

    /// <summary>Completes after a finite source (a WAV file) has been processed and flushed.</summary>
    public Task Completion => completion.Task;

    public void Start()
    {
        if (worker is not null)
        {
            throw new InvalidOperationException("Already started.");
        }
        worker = new Thread(Run) { IsBackground = true, Name = "VoicePc listening pipeline" };
        worker.Start();
        source.Start();
    }

    public async ValueTask DisposeAsync()
    {
        source.Stop();
        packets.CompleteAdding();
        if (worker is null)
        {
            events.Writer.TryComplete(); // never started
            completion.TrySetResult();
        }
        await completion.Task.ConfigureAwait(false);
        source.PacketCaptured -= OnPacket;
        source.StatusChanged -= OnStatus;
        source.Completed -= OnSourceCompleted;
        source.Dispose();
        pipeline.Dispose();
        packets.Dispose();
    }

    private void OnPacket(CapturePacket packet)
    {
        if (packets.IsAddingCompleted)
        {
            return;
        }
        if (markNextDiscontinuity && !packet.Discontinuity)
        {
            packet = new CapturePacket { Samples = packet.Samples, SampleRate = packet.SampleRate, Timestamp = packet.Timestamp, Discontinuity = true };
        }
        try
        {
            if (source.SupportsBackpressure)
            {
                packets.Add(packet); // replay: wait for the pipeline instead of dropping
                return;
            }
            if (packets.TryAdd(packet))
            {
                markNextDiscontinuity = false;
                int dropped = Interlocked.Exchange(ref droppedSinceReport, 0);
                if (dropped > 0)
                {
                    Publish(new AudioDropped(MonoClock.Now, dropped, "pipeline fell behind"));
                }
            }
            else
            {
                // Never block the capture thread: drop and mark the gap so Layer 2 does not join audio across it.
                markNextDiscontinuity = true;
                Interlocked.Increment(ref droppedSinceReport);
            }
        }
        catch (InvalidOperationException)
        {
            // Adding completed while stopping.
        }
    }

    private void OnStatus(CaptureStatus status) => Publish(new CaptureStatusChanged(MonoClock.Now, status));

    private void OnSourceCompleted()
    {
        try
        {
            packets.CompleteAdding();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Run()
    {
        try
        {
            foreach (var packet in packets.GetConsumingEnumerable())
            {
                pipeline.Process(packet);
            }
            pipeline.Flush();
            int dropped = Interlocked.Exchange(ref droppedSinceReport, 0);
            if (dropped > 0)
            {
                Publish(new AudioDropped(MonoClock.Now, dropped, "pipeline fell behind"));
            }
        }
        catch (Exception ex)
        {
            Publish(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Stopped, null, null, $"Pipeline error: {ex.Message}")));
        }
        finally
        {
            events.Writer.TryComplete();
            completion.TrySetResult();
        }
    }

    private void Publish(SpeechEvent e)
    {
        events.Writer.TryWrite(e);
        trace?.Write(e);
    }
}
