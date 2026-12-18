using System.Diagnostics;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>What the frame thread made of one frame: numbers only (the frame itself is already reused).</summary>
/// <param name="FrameTMs">When the camera took it (app clock).</param>
/// <param name="DoneTMs">When the models were done with it (app clock).</param>
public sealed record FrameResult(long FrameTMs, long DoneTMs, FaceObservation? Face, HandObservation? Hand);

/// <summary>The frame thread's numbers since the last <see cref="VisionEngine.TakeStats"/>.</summary>
public sealed record EngineStats(double Fps, long Frames, long Dropped, Dictionary<string, double> MsPerModel, double? FrameToResultP50Ms, double? FrameToResultP95Ms);

/// <summary>
/// The camera, the models and the frame thread (Step 3). The models load the first time the camera goes on and stay
/// loaded; the camera opens and closes with "camera on" / "camera off". The frame thread runs below normal priority
/// (speech first): each frame through the face tracker, and the hand tracker with --gesture=all, then
/// <see cref="Observed"/> on that thread.
/// </summary>
public sealed class VisionEngine : IAsyncDisposable
{
    private readonly GestureConfig _config;
    private readonly bool _hands;
    private readonly IClock _clock;
    private readonly string _root;
    private readonly SemaphoreSlim _switch = new(1, 1);
    private readonly Lock _statsGate = new();
    private readonly List<double> _latencies = [];
    private VisionModels? _models;
    private FaceTracker? _face;
    private HandTracker? _hand;
    private Camera? _camera;
    private Thread? _thread;
    private volatile bool _running;
    private long _frames;
    private long _statsFrames;
    private long _statsDropped;
    private long _statsTicks = Stopwatch.GetTimestamp();
    private int _errors;
    private int _handlerErrors;

    /// <param name="root">The repository's top folder: gesture.models.folder and cache_folder are under it unless absolute.</param>
    public VisionEngine(GestureConfig config, bool hands, IClock clock, string root)
    {
        _config = config;
        _hands = hands;
        _clock = clock;
        _root = root;
    }

    /// <summary>Each frame's result, on the frame thread. Keep handlers short.</summary>
    public event Action<FrameResult>? Observed;

    /// <summary>A frame failed in a model (first time and every 100th): the message.</summary>
    public event Action<string>? Failed;

    public bool Running => _running;

    public VisionCamera? Camera => _camera?.Info;

    public IReadOnlyDictionary<string, string> Devices => _models?.Devices ?? new Dictionary<string, string>();

    /// <summary>The devices OpenVINO offers here (empty before the models load).</summary>
    public IReadOnlyList<string> Available => _models?.Available ?? [];

    public long ModelLoadMs => _models?.LoadMs ?? 0;

    public FrameResult? Last { get; private set; }

    public long Frames => Interlocked.Read(ref _frames);

    private string Under(string path) => Path.IsPathRooted(path) ? path : Path.Combine(_root, path);

    /// <summary>Loads the models (first time only, off the caller's thread) and opens the camera. Throws when either fails.</summary>
    public async Task StartAsync(CancellationToken cancel)
    {
        await _switch.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (_running) return;
            if (_models is null)
            {
                var models = await Task.Run(() => VisionModels.Load(Under(_config.Models.Folder), _config.Models.Devices, Under(_config.Models.CacheFolder), _hands), cancel)
                    .ConfigureAwait(false);
                _models = models;
                _face = new FaceTracker(models.FaceDetector, models.FaceMesh, models.Blendshapes, _config.Models);
                if (_hands) _hand = new HandTracker(models.PalmDetector!, models.HandLandmarks!, models.Embedder, models.Classifier, _config.Hands);
            }
            _camera = await Vision.Camera.OpenAsync(_config.Camera, _clock, cancel).ConfigureAwait(false);
            _face!.Reset();
            _hand?.Reset();
            _running = true;
            lock (_statsGate)
            {
                _statsFrames = Frames;
                _statsDropped = 0;
                _statsTicks = Stopwatch.GetTimestamp();
                _latencies.Clear();
            }
            _thread = new Thread(Loop) { IsBackground = true, Name = "Vision frames", Priority = ThreadPriority.BelowNormal };
            _thread.Start(_camera);
        }
        finally
        {
            _switch.Release();
        }
    }

    /// <summary>Closes the camera (the models stay loaded).</summary>
    public async Task StopAsync()
    {
        await _switch.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_running) return;
            _running = false;
            _thread?.Join();
            _thread = null;
            if (_camera is { } camera)
            {
                lock (_statsGate) _statsDropped += camera.Dropped;
                _camera = null;
                await camera.DisposeAsync().ConfigureAwait(false);
            }
            Last = null;
        }
        finally
        {
            _switch.Release();
        }
    }

    private void Loop(object? state)
    {
        var camera = (Camera)state!;
        while (_running)
        {
            var frame = camera.Next(TimeSpan.FromMilliseconds(200));
            if (frame is null) continue;
            FaceObservation? face = null;
            HandObservation? hand = null;
            try
            {
                face = _face!.Process(frame);
                if (_hand is not null) hand = _hand.Process(frame);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (_errors++ % 100 == 0) Failed?.Invoke($"a frame failed in the models: {e.Message.Split('\n')[0].Trim()}");
            }
            finally
            {
                camera.Return(frame);
            }
            var result = new FrameResult(frame.TMs, _clock.NowMs, face, hand);
            Last = result;
            Interlocked.Increment(ref _frames);
            lock (_statsGate)
            {
                if (_latencies.Count < 10_000) _latencies.Add(result.DoneTMs - result.FrameTMs);
            }
            // A handler's failure (the head pointer, gestures) is said every 100th time; it never stops the frames.
            try
            {
                Observed?.Invoke(result);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (_handlerErrors++ % 100 == 0) Failed?.Invoke($"a frame's result failed: {e.GetType().Name}: {e.Message.Split('\n')[0].Trim()}");
            }
        }
    }

    /// <summary>Frames a second, frames, dropped, ms per model and frame-to-result times since the last call.</summary>
    public EngineStats TakeStats()
    {
        lock (_statsGate)
        {
            var now = Stopwatch.GetTimestamp();
            var seconds = Stopwatch.GetElapsedTime(_statsTicks, now).TotalSeconds;
            var frames = Frames - _statsFrames;
            var dropped = _statsDropped + (_camera?.Dropped ?? 0);
            var sorted = _latencies.Order().ToList();
            var stats = new EngineStats(seconds <= 0 ? 0 : Math.Round(frames / seconds, 1), frames, dropped,
                _models?.TakeMsPerModel() ?? [], Percentile(sorted, 0.5), Percentile(sorted, 0.95));
            _statsFrames = Frames;
            _statsDropped = -(_camera?.Dropped ?? 0);
            _statsTicks = now;
            _latencies.Clear();
            return stats;
        }
    }

    /// <summary>The value at <paramref name="p"/> of sorted values (nearest rank); null for none.</summary>
    public static double? Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _models?.Dispose();
        _models = null;
        _switch.Dispose();
    }
}
