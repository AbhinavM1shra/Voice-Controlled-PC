using System.Diagnostics;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>The frame thread's numbers since the last <see cref="VisionEngine.TakeStats"/>.</summary>
/// <param name="Skipped">Frames left out on purpose (Step 9's step-down 1, while someone speaks); Fps does not count them.</param>
/// <param name="CameraDelayP50Ms">Step 9: from the camera taking a frame to the frame reaching the lane (the camera's and Windows' share).</param>
public sealed record EngineStats(double Fps, long Frames, long Dropped, Dictionary<string, double> MsPerModel, double? FrameToResultP50Ms, double? FrameToResultP95Ms,
    long Skipped = 0, double Seconds = 0, double? CameraDelayP50Ms = null, double? CameraDelayP95Ms = null)
{
    /// <summary>21 Dec 2026: the frame thread's ms per frame (p95, longest) and the longest wait between two frames.</summary>
    public double? WorkP95Ms { get; init; }
    public double? WorkMaxMs { get; init; }
    public double? LongestGapMs { get; init; }
}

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
    private readonly List<double> _delays = [];
    private readonly List<double> _work = [];
    private double _longestGap;
    private long _lastPickTicks;
    private VisionModels? _models;
    private FaceTracker? _face;
    private FacePresence? _presence;
    private readonly bool _faceMesh;
    private HandTracker? _hand;
    private Camera? _camera;
    private Thread? _thread;
    private volatile bool _running;
    private long _frames;
    private long _statsFrames;
    private long _skipped;
    private long _statsSkipped;
    private long _lastProcessedTMs = long.MinValue / 4;
    private volatile int _stepDown;
    private long _statsDropped;
    private long _statsTicks = Stopwatch.GetTimestamp();
    private int _errors;
    private int _handlerErrors;

    /// <param name="root">The repository's top folder: gesture.models.folder and cache_folder are under it unless absolute.</param>
    /// <param name="faceMesh">The face mesh and blendshapes run (head pointer, face gestures); without (--gesture=hands) only the face detector, every hands.face_check_ms.</param>
    public VisionEngine(GestureConfig config, bool hands, IClock clock, string root, bool faceMesh = true)
    {
        _config = config;
        CameraChoice = config.Camera;
        _hands = hands;
        _faceMesh = faceMesh;
        _clock = clock;
        _root = root;
    }

    /// <summary>Each frame's result, on the frame thread. Keep handlers short.</summary>
    public event Action<FrameResult>? Observed;

    /// <summary>
    /// Each frame's face, on the frame thread, as soon as the face models are done and before the hand models run
    /// (the result's Hand is null): the head pointer's, so the hands do not delay the cursor (Step 9).
    /// </summary>
    public event Action<FrameResult>? FaceObserved;

    /// <summary>
    /// --gesture-window: each processed frame, on the frame thread, before it goes back to the camera. The handler
    /// copies what it needs at once (the frame's buffer is reused) and keeps it in memory.
    /// </summary>
    public Action<VideoFrame>? FrameShown { get; set; }

    /// <summary>A frame failed in a model (first time and every 100th): the message.</summary>
    public event Action<string>? Failed;

    public bool Running => _running;

    /// <summary>The camera is open, or is just being opened: from here on its light can be on. Raised when that changes, on any thread.</summary>
    public bool IsCameraOpen { get; private set; }

    public event Action? CameraChanged;

    internal void SetCamera(bool open)
    {
        if (IsCameraOpen == open) return;
        IsCameraOpen = open;
        CameraChanged?.Invoke();
    }

    public VisionCamera? Camera => _camera?.Info;

    public IReadOnlyDictionary<string, string> Devices => _models?.Devices ?? new Dictionary<string, string>();

    /// <summary>The devices OpenVINO offers here (empty before the models load).</summary>
    public IReadOnlyList<string> Available => _models?.Available ?? [];

    public long ModelLoadMs => _models?.LoadMs ?? 0;

    public FrameResult? Last { get; private set; }

    /// <summary>How light the last picture was, from 0 (black) to 1. Looked at four times a second.</summary>
    public double Light { get; private set; } = 1;

    private long _lightAt = long.MinValue / 2;

    public long Frames => Interlocked.Read(ref _frames);

    /// <summary>Someone is speaking now (set by the lane): at step-down 1 and up, frames come at performance.speech_fps then.</summary>
    public Func<bool>? Speaking { get; set; }

    /// <summary>The camera that opens next: gesture.camera, or what the user has chosen in the app.</summary>
    public CameraConfig CameraChoice { get; set; }

    /// <summary>The camera that was asked for is not there, so the one in front is used; null: it is there.</summary>
    public string? MissingCamera => _camera?.Missing;

    /// <summary>False: the hand models are loaded, but don't run (the user has turned hand gestures off meanwhile).</summary>
    public volatile bool HandsOn = true;

    /// <summary>Whether the hand that is followed does something, at this frame's time: otherwise another one is looked for. On the frame thread.</summary>
    public Func<HandObservation, long, bool>? HandInUse { get; set; }

    /// <summary>So many times another hand was followed.</summary>
    public int HandChanges => _hand?.Changes ?? 0;

    /// <summary>Step 9's level: 1 fewer frames while speaking, 2 also blendshapes every other frame, 3 also no hands.</summary>
    public int StepDown
    {
        get => _stepDown;
        set
        {
            _stepDown = Math.Clamp(value, 0, 3);
            if (_face is { } face) face.BlendshapesEvery = _stepDown >= 2 ? 2 : 1;
        }
    }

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
                var models = await Task.Run(() => VisionModels.Load(Under(_config.Models.Folder), _config.Models.Devices, Under(_config.Models.CacheFolder), _hands, _faceMesh), cancel)
                    .ConfigureAwait(false);
                _models = models;
                if (models.FaceMesh is { } mesh)
                {
                    _face = new FaceTracker(models.FaceDetector, mesh, models.Blendshapes, _config.Models, _config.Face.MinPresence);
                    _face.BlendshapesEvery = _stepDown >= 2 ? 2 : 1;
                }
                else
                {
                    _presence = new FacePresence(models.FaceDetector, _config.Face.MinPresence, _config.Hands.FaceCheckMs);
                }
                if (_hands) _hand = new HandTracker(models.PalmDetector!, models.HandLandmarks!, models.Embedder, models.Classifier, _config.Hands) { InUse = (hand, at) => HandInUse?.Invoke(hand, at) ?? true };
            }
            SetCamera(true);
            _camera = await Vision.Camera.OpenAsync(CameraChoice, _clock, cancel).ConfigureAwait(false);
            _face?.Reset();
            _presence?.Reset();
            _hand?.Reset();
            _running = true;
            lock (_statsGate)
            {
                _statsFrames = Frames;
                _statsDropped = 0;
                _statsTicks = Stopwatch.GetTimestamp();
                _latencies.Clear();
                _work.Clear();
                _longestGap = 0;
                _lastPickTicks = 0;
            }
            // Normal priority (21 Dec 2026; was below normal): with hands-free speech, OCR and screen reads busy, Windows
            // starved the frame thread for 4-12 s at a time. Its share of the CPU is small (the models run on the NPU),
            // and while someone speaks step-down 1 still leaves frames out (performance.speech_fps).
            _thread = new Thread(Loop) { IsBackground = true, Name = "Vision frames", Priority = ThreadPriority.Normal };
            _thread.Start(_camera);
        }
        finally
        {
            if (!_running) SetCamera(false);
            _switch.Release();
        }
    }

    /// <summary>Closes the camera (the models stay loaded).</summary>
    public async Task StopAsync()
    {
        await _switch.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_running)
            {
                SetCamera(false); // there is none open, and whoever shows it must not think so
                return;
            }
            _running = false;
            _thread?.Join();
            _thread = null;
            lock (_statsGate) _lastPickTicks = 0; // the camera off is no gap
            if (_camera is { } camera)
            {
                lock (_statsGate) _statsDropped += camera.Dropped;
                _camera = null;
                await camera.DisposeAsync().ConfigureAwait(false);
            }
            SetCamera(false);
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
            var picked = Stopwatch.GetTimestamp();
            if (_lastPickTicks != 0)
            {
                var gap = Stopwatch.GetElapsedTime(_lastPickTicks, picked).TotalMilliseconds;
                lock (_statsGate) _longestGap = Math.Max(_longestGap, gap);
            }
            _lastPickTicks = picked;
            // Step-down 1 and up: while someone speaks, frames at performance.speech_fps (the rest left out).
            if (_stepDown >= 1 && frame.TMs - _lastProcessedTMs < 1000.0 / _config.Performance.SpeechFps - 5 && (Speaking?.Invoke() ?? false))
            {
                camera.Return(frame);
                Interlocked.Increment(ref _skipped);
                continue;
            }
            _lastProcessedTMs = frame.TMs;
            var arrivedTMs = frame.ArrivedTMs;
            FaceObservation? face = null;
            HandObservation? hand = null;
            int? facesSeen = null;
            try
            {
                if (_face is not null) face = _face.Process(frame);
                else if (_presence is not null) facesSeen = _presence.Update(frame);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (_errors++ % 100 == 0) Failed?.Invoke($"a frame failed in the models: {e.Message.Split('\n')[0].Trim()}");
            }
            Notify(FaceObserved, new FrameResult(frame.TMs, _clock.NowMs, face, null) { FacesSeen = facesSeen });
            try
            {
                if (_hand is not null && HandsOn && _stepDown < 3) hand = _hand.Process(frame);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (_errors++ % 100 == 0) Failed?.Invoke($"a frame failed in the models: {e.Message.Split('\n')[0].Trim()}");
            }
            finally
            {
                try
                {
                    FrameShown?.Invoke(frame);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // The live window is for testing: it never stops the frames.
                }
                // The camera test in the app says "it is black", and "more light".
                if (frame.TMs - _lightAt >= 250) (_lightAt, Light) = (frame.TMs, frame.Light());
                camera.Return(frame);
            }
            var result = new FrameResult(frame.TMs, _clock.NowMs, face, hand) { FacesSeen = facesSeen };
            Last = result;
            Interlocked.Increment(ref _frames);
            lock (_statsGate)
            {
                if (_latencies.Count < 10_000) _latencies.Add(result.DoneTMs - result.FrameTMs);
                if (_delays.Count < 10_000) _delays.Add(arrivedTMs - result.FrameTMs);
            }
            Notify(Observed, result);
            var work = Stopwatch.GetElapsedTime(picked).TotalMilliseconds;
            lock (_statsGate)
            {
                if (_work.Count < 10_000) _work.Add(work);
            }
        }
    }

    /// <summary>A handler's failure (the head pointer, gestures) is said every 100th time; it never stops the frames.</summary>
    private void Notify(Action<FrameResult>? handlers, FrameResult result)
    {
        try
        {
            handlers?.Invoke(result);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_handlerErrors++ % 100 == 0) Failed?.Invoke($"a frame's result failed: {e.GetType().Name}: {e.Message.Split('\n')[0].Trim()}");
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
            var skipped = Interlocked.Read(ref _skipped) - _statsSkipped;
            var dropped = _statsDropped + (_camera?.Dropped ?? 0);
            var sorted = _latencies.Order().ToList();
            var delays = _delays.Order().ToList();
            var work = _work.Order().ToList();
            var stats = new EngineStats(seconds <= 0 ? 0 : Math.Round(frames / seconds, 1), frames, dropped,
                _models?.TakeMsPerModel() ?? [], Percentile(sorted, 0.5), Percentile(sorted, 0.95), skipped, seconds,
                Percentile(delays, 0.5), Percentile(delays, 0.95))
            {
                WorkP95Ms = Percentile(work, 0.95) is { } w95 ? Math.Round(w95, 1) : null,
                WorkMaxMs = work.Count > 0 ? Math.Round(work[^1], 1) : null,
                // A gap still running counts too (a thread starved right now).
                LongestGapMs = _lastPickTicks == 0 ? null : Math.Round(Math.Max(_longestGap, Stopwatch.GetElapsedTime(_lastPickTicks, now).TotalMilliseconds), 0),
            };
            _work.Clear();
            _longestGap = 0;
            _statsFrames = Frames;
            _statsSkipped += skipped;
            _statsDropped = -(_camera?.Dropped ?? 0);
            _statsTicks = now;
            _latencies.Clear();
            _delays.Clear();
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
