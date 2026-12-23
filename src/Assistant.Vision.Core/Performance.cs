using System.Globalization;

namespace Assistant.Vision;

/// <summary>
/// Jitter at rest (Step 9): the head pointer's cursor, frame by frame. In each second whose positions stay within
/// performance.jitter_rest_px (the user holding still), the mean frame-to-frame move in pixels; the median of those
/// seconds is the jitter. Target: 2 px at most.
/// </summary>
public sealed class JitterMeter(PerformanceConfig config)
{
    private readonly Lock _gate = new();
    private readonly List<(long TMs, int X, int Y)> _window = [];
    private readonly List<double> _rest = [];

    public void Add(long tMs, int x, int y)
    {
        lock (_gate)
        {
            _window.Add((tMs, x, y));
            if (tMs - _window[0].TMs < 1000) return;
            var minX = _window.Min(p => p.X);
            var maxX = _window.Max(p => p.X);
            var minY = _window.Min(p => p.Y);
            var maxY = _window.Max(p => p.Y);
            if (Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY)) <= config.JitterRestPx && _window.Count > 2)
            {
                var sum = 0.0;
                for (var i = 1; i < _window.Count; i++)
                {
                    var dx = _window[i].X - _window[i - 1].X;
                    var dy = _window[i].Y - _window[i - 1].Y;
                    sum += Math.Sqrt(dx * dx + dy * dy);
                }
                if (_rest.Count < 10_000) _rest.Add(sum / (_window.Count - 1));
            }
            _window.Clear();
        }
    }

    /// <summary>Still seconds waiting for <see cref="Take"/>.</summary>
    public int StillSeconds
    {
        get
        {
            lock (_gate) return _rest.Count;
        }
    }

    /// <summary>The median jitter of the still seconds since the last call, px; null without one.</summary>
    public double? Take()
    {
        lock (_gate)
        {
            if (_rest.Count == 0) return null;
            var median = HeadCalibration.Median(_rest);
            _rest.Clear();
            return Math.Round(median, 2);
        }
    }
}

/// <summary>
/// Parakeet's decode time with the camera on (Step 9). Without the camera an utterance takes about
/// performance.decode_base_ms plus decode_ms_per_audio_s for each second of audio (2200 utterances, camera off);
/// utterances decoded in this run with the camera off (performance.decode_window or more) move that line by their
/// median difference. Each utterance decoded with the camera on is compared with the line; the slowdown is the
/// median of the last performance.decode_window of them. It counts (<see cref="Slowed"/>) only against a line
/// measured in this run (the PC's power state alone moves decode times by 100 ms and more, so the stored line
/// cannot tell the camera's cost from a PC on battery), and only when it is above performance.decode_slowdown_ms
/// by more than its own noise (one utterance's decode varies by 150 ms and more). <see cref="Restart"/> after a
/// step-down: the next judgement is on utterances decoded after it.
/// </summary>
public sealed class DecodeWatch(PerformanceConfig config)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<int, (int? DecodeMs, int? AudioMs, bool CameraOn)> _pending = [];
    private readonly List<double> _off = [];
    private readonly Queue<double> _on = new();

    public void Decoded(int utteranceId, int decodeMs, bool cameraOn) => Pair(utteranceId, decodeMs, null, cameraOn);

    public void Audio(int utteranceId, int audioMs, bool cameraOn) => Pair(utteranceId, null, audioMs, cameraOn);

    private void Pair(int id, int? decodeMs, int? audioMs, bool cameraOn)
    {
        lock (_gate)
        {
            var (d, a, on) = _pending.TryGetValue(id, out var seen) ? seen : (null, null, cameraOn);
            d ??= decodeMs;
            a ??= audioMs;
            on |= cameraOn;
            if (d is not { } decode || a is not { } audio)
            {
                _pending[id] = (d, a, on);
                if (_pending.Count > 64) _pending.Remove(_pending.Keys.Min());
                return;
            }
            _pending.Remove(id);
            if (audio <= 0) return;
            var difference = decode - Line(audio);
            if (!on)
            {
                _off.Add(difference);
                if (_off.Count > 50) _off.RemoveAt(0);
                return;
            }
            _on.Enqueue(difference - Shift());
            while (_on.Count > config.DecodeWindow) _on.Dequeue();
        }
    }

    private double Line(int audioMs) => config.DecodeBaseMs + config.DecodeMsPerAudioS * audioMs / 1000.0;

    /// <summary>How far this PC's camera-off decodes sit from the line, ms (0 until decode_window of them).</summary>
    private double Shift() => _off.Count < config.DecodeWindow ? 0 : HeadCalibration.Median(_off);

    /// <summary>What an utterance of this length takes without the camera, ms.</summary>
    public double Baseline(int audioMs)
    {
        lock (_gate) return Line(audioMs) + Shift();
    }

    /// <summary>The median slowdown of the last decode_window utterances decoded with the camera on, ms; null before that many.</summary>
    public double? Slowdown()
    {
        lock (_gate) return _on.Count < config.DecodeWindow ? null : Math.Round(HeadCalibration.Median(_on), 1);
    }

    /// <summary>The line was measured in this run (decode_window utterances or more decoded with the camera off).</summary>
    public bool Measured
    {
        get
        {
            lock (_gate) return _off.Count >= config.DecodeWindow;
        }
    }

    /// <summary>
    /// Against a line measured in this run, the slowdown is above decode_slowdown_ms by more than the median's own
    /// noise (1.25 sd / sqrt n).
    /// </summary>
    public bool Slowed()
    {
        lock (_gate)
        {
            if (_on.Count < config.DecodeWindow || _off.Count < config.DecodeWindow) return false;
            var median = HeadCalibration.Median(_on);
            var mean = _on.Average();
            var sd = Math.Sqrt(_on.Sum(x => (x - mean) * (x - mean)) / (_on.Count - 1));
            return median > config.DecodeSlowdownMs + 1.25 * sd / Math.Sqrt(_on.Count);
        }
    }

    /// <summary>Forget the camera-on decodes (after a step-down changed what the camera costs).</summary>
    public void Restart()
    {
        lock (_gate) _on.Clear();
    }
}

/// <summary>
/// The step-downs (Step 9), one level at a time when the lane is the bottleneck (frames under
/// performance.target_fps, counting the frames left out on purpose, while the camera's frames were dropped
/// waiting for the lane: a camera slowed by dim light is not the lane's to fix) or Parakeet is clearly slower
/// (<see cref="DecodeWatch.Slowed"/>): 1, the camera at performance.speech_fps while someone speaks; 2, blendshapes
/// every other frame; 3, hand gestures off (with --gesture=all only). Back up one level after
/// performance.step_up_after_s with neither.
/// </summary>
/// <param name="head">The face mesh and blendshapes run (--gesture, --gesture=all). With --gesture=hands there are no
/// blendshapes to thin and the hands are the whole point, so only step-down 1 applies.</param>
public sealed class StepDowns(PerformanceConfig config, double statsEveryS, bool hands, bool head = true)
{
    private int _good;

    public int Level { get; private set; }

    public int Max => !head ? 1 : hands ? 3 : 2;

    /// <summary>One stats period. The new level and why when it changed; null when it did not.</summary>
    /// <param name="fps">Frames handled plus frames left out on purpose, a second.</param>
    /// <param name="dropped">Camera frames dropped while the lane was busy.</param>
    /// <param name="slowDecode">Parakeet is clearly slower with the camera (<see cref="DecodeWatch.Slowed"/>).</param>
    /// <param name="decodeSlowdownMs">By how much, for the line.</param>
    public (int Level, string Why)? Update(double fps, long dropped, bool slowDecode = false, double? decodeSlowdownMs = null)
    {
        var slowFrames = fps > 0 && fps < config.TargetFps && dropped > 0;
        if (slowFrames || slowDecode)
        {
            _good = 0;
            if (Level >= Max) return null;
            Level++;
            var why = slowDecode
                ? string.Create(CultureInfo.InvariantCulture, $"Parakeet {decodeSlowdownMs:0} ms slower than without the camera (more than {config.DecodeSlowdownMs:0})")
                : string.Create(CultureInfo.InvariantCulture, $"{fps:0.0} frames a second (under {config.TargetFps:0}), {dropped} dropped");
            return (Level, $"step down to {Level} ({Name(Level)}): {why}");
        }
        if (Level == 0) return null;
        _good++;
        if (_good * statsEveryS < config.StepUpAfterS) return null;
        _good = 0;
        Level--;
        return (Level, Level == 0 ? string.Create(CultureInfo.InvariantCulture, $"step up to 0 (full rate): {config.StepUpAfterS:0} s without slow frames or decodes") : $"step up to {Level} ({Name(Level)})");
    }

    public static string Name(int level) => level switch
    {
        0 => "full rate",
        1 => "fewer frames while speaking",
        2 => "blendshapes every other frame",
        _ => "hand gestures off",
    };
}
