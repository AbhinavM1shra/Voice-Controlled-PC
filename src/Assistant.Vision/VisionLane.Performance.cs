using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Step 9: how the lane keeps out of speech's way. Each stats period: the frames a second (counting the ones left
/// out on purpose), Parakeet's slowdown with the camera on, and the step-down level from them (each change logged and
/// printed); the head pointer's jitter at rest; the camera off after camera.idle_off_minutes with no face; and the
/// camera opened again when it stops sending frames (21 Dec 2026: after the PC slept it never came back).
/// </summary>
public sealed partial class VisionLane
{
    private StepDowns? _steps;
    private DecodeWatch? _decodes;
    private long _lastFaceMs;
    private long _openedMs;
    private long _reopenedMs = long.MinValue / 4;

    /// <summary>The camera must have been open this long, and reopened no sooner than this, before no frames reopen it.</summary>
    private const long StallReopenMs = 20_000;

    /// <summary>A line for the console only (step-downs). Set by Assistant.Voice.</summary>
    public Action<string>? Note { get; set; }

    /// <summary>The step-down level now (0: full rate).</summary>
    public int StepDownLevel => _steps?.Level ?? 0;

    private void StartPerformance()
    {
        _decodes = new DecodeWatch(_config.Performance);
        if (_engine is null) return;
        _steps = new StepDowns(_config.Performance, _config.StatsEveryS, Flag.Hands, Flag.Head);
        _engine.Speaking = () => Speaking(_clock.NowMs);
        _lastFaceMs = _clock.NowMs;
    }

    /// <summary>Parakeet decoded an utterance in this many ms (Blocks 1-4's OnDecoded).</summary>
    public void Decoded(int utteranceId, int decodeMs) => _decodes?.Decoded(utteranceId, decodeMs, CameraRunning);

    /// <summary>That utterance's audio was this long (Blocks 1-4's OnAudio).</summary>
    public void AudioDecoded(int utteranceId, int audioMs) => _decodes?.Audio(utteranceId, audioMs, CameraRunning);

    private bool CameraRunning => State.CameraOn && _engine?.Running == true;

    private void FaceSeen(FrameResult result)
    {
        // With --gesture=hands a hand in view says someone is there too (sitting back, the face detector may not see the face).
        if (result.FacePresent || (!Flag.Head && result.Hand is not null)) Volatile.Write(ref _lastFaceMs, _clock.NowMs);
    }

    /// <summary>One stats period: the step-down level and the idle camera.</summary>
    private void PerformancePeriod(EngineStats? engine)
    {
        if (_engine is null || _steps is null) return;
        // A period that saw the camera open (and the models' first frames) is not judged.
        if (CameraRunning && engine is { Seconds: > 0 } && _clock.NowMs - Volatile.Read(ref _openedMs) > (engine.Seconds + 1) * 1000)
        {
            var capacity = (engine.Frames + engine.Skipped) / engine.Seconds;
            if (_steps.Update(capacity, engine.Dropped, _decodes?.Slowed() == true, _decodes?.Slowdown()) is { } change)
            {
                _engine.StepDown = change.Level;
                _decodes?.Restart();
                _log.Write(Session(VisionEvent.Change, change.Why));
                Note?.Invoke($"  Vision: {change.Why}.");
            }
        }
        // A whole period with no frame while the camera is on: the PC slept, or the driver reset the camera. Open it again.
        var now = _clock.NowMs;
        if (CameraRunning && engine is { Frames: 0, Seconds: > 0 } && now - Volatile.Read(ref _openedMs) > StallReopenMs && now - _reopenedMs > StallReopenMs)
        {
            _reopenedMs = now;
            _log.Write(Session(VisionEvent.Change, string.Create(CultureInfo.InvariantCulture, $"no frames for {engine.Seconds:0} s: camera opened again")));
            Note?.Invoke(string.Create(CultureInfo.InvariantCulture, $"  Vision: no frames from the camera for {engine.Seconds:0} s (did the PC sleep?): opening it again."));
            SwitchCamera(on: false, "no frames");
            SwitchCamera(on: true, "no frames");
            return;
        }
        var idleMs = (long)(_config.Camera.IdleOffMinutes * 60_000);
        if (_choices.OffWhenAway && CameraRunning && _clock.NowMs - Volatile.Read(ref _lastFaceMs) > idleMs)
        {
            VisionReply reply;
            lock (_gate) reply = State.IdleOff();
            if (!reply.Changed) return;
            SwitchCamera(on: false, string.Create(CultureInfo.InvariantCulture, $"no face for {_config.Camera.IdleOffMinutes:0.#} minutes"));
            Say(reply.Say, true, new LaneNews(LaneNewsKind.CameraIdle, Minutes: _config.Camera.IdleOffMinutes));
        }
    }

    /// <summary>The camera opened: the idle clock starts again.</summary>
    private void CameraOpened()
    {
        Volatile.Write(ref _lastFaceMs, _clock.NowMs);
        Volatile.Write(ref _openedMs, _clock.NowMs);
    }

    private string? PerformanceStatusLine()
    {
        if (_engine is null || _steps is null) return null;
        var slowdown = _decodes?.Slowdown() is { } d
            ? string.Create(CultureInfo.InvariantCulture, $"Parakeet {d:+0;-0;0} ms with the camera (median of {_config.Performance.DecodeWindow}; a 1 s utterance takes {_decodes.Baseline(1000):0} ms without, ") +
              (_decodes.Measured ? "measured in this run)" : "from the stored line: shown, not acted on until utterances decoded with the camera off measure it)")
            : $"fewer than {_config.Performance.DecodeWindow} utterances decoded with the camera yet";
        // The jitter is the head pointer's: none with --gesture=hands.
        var jitter = _head is null ? "" : (_lastJitter is { } j ? string.Create(CultureInfo.InvariantCulture, $"jitter at rest {j:0.0} px") : "no still second yet for the jitter") + "; ";
        return $"  Step-down {_steps.Level} of {_steps.Max} ({StepDowns.Name(_steps.Level)}); {jitter}{slowdown}.";
    }

    private double? _lastJitter;

    /// <summary>
    /// "vision bench" (Step 9): every model, face and hand, on NPU, GPU and CPU in turn, 100 runs each on blank input;
    /// one line per model with the median (and p95) ms on each device. Off the frame thread; the camera keeps running.
    /// </summary>
    public Task<IReadOnlyList<string>> BenchAsync() => !Flag.Camera
        ? Task.FromResult<IReadOnlyList<string>>(["  vision bench needs the models: start with --gesture (--gesture=mouse loads none)."])
        : Task.Run<IReadOnlyList<string>>(() =>
    {
        string Under(string path) => Path.IsPathRooted(path) ? path : Path.Combine(_root, path);
        var results = VisionModels.Bench(Under(_config.Models.Folder), Under(_config.Models.CacheFolder), ["NPU", "GPU", "CPU"], hands: true);
        var lines = new List<string> { "  Vision bench: median (p95) ms per run, blank input, 100 runs after 5 warm-up runs:" };
        foreach (var model in results.GroupBy(r => r.Model))
        {
            lines.Add($"    {model.Key}: " + string.Join(", ", model.Select(r => r.MedianMs is { } ms ? string.Create(CultureInfo.InvariantCulture, $"{r.Device} {ms:0.00} ({r.P95Ms:0.00})") : $"{r.Device} -- ({r.Error})")));
        }
        foreach (var device in results.GroupBy(r => r.Device))
        {
            if (device.All(r => r.MedianMs is not null))
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"    {device.Key} face ({device.Where(r => r.Model.StartsWith("face", StringComparison.Ordinal)).Sum(r => r.MedianMs!.Value):0.00} ms) + hand ({device.Where(r => !r.Model.StartsWith("face", StringComparison.Ordinal)).Sum(r => r.MedianMs!.Value):0.00} ms) a frame"));
        }
        return lines;
    });
}
