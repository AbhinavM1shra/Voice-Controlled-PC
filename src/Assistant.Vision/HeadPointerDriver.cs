using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// The head pointer (Step 4), on the frame thread: the head pose through the Kalman and 1€ filters, mapped to the primary
/// screen (absolute or joystick), snapped to the nearest control (bubble cursor), the cursor moved there (marked
/// SendInput, at most pointer.rate_hz), the overlay kept current, dwell clicks counted, and calibration run when
/// asked. It moves the cursor and nothing else: a dwell click is handed to the lane as a click to publish on Block 8.
/// The cursor stays put while the pointer is paused, while Block 10 acts, during calibration, and for
/// pointer.mouse_yield_ms after the mouse moved by hand.
/// </summary>
public sealed class HeadPointerDriver : IDisposable
{
    private readonly GestureConfig _config;
    private readonly IClock _clock;
    private readonly ProfileStore _store;
    private readonly Func<IReadOnlyList<ControlRef>> _controls;
    private HeadSmoother _yaw;
    private HeadSmoother _pitch;
    private volatile HeadSmoother[]? _steadied;
    private readonly Snapper _snapper;
    private readonly Dwell _dwell;
    private readonly CursorMover _cursor;
    private readonly OverlayHost _overlay = new();

    /// <summary>In the colours of the program around it; null: the console's.</summary>
    public Func<LaneColors?>? Colors
    {
        init => _overlay.Colors = value;
    }
    private readonly JitterMeter _jitter;
    private readonly Lock _latencyGate = new();
    private readonly List<double> _latencies = [];
    private HeadProfile? _profile;
    private HeadCalibration? _calibration;
    private (double X, double Y)? _point;
    private long _lastFrameMs;
    private readonly MouseYield _yield;
    private bool _recenter;
    private readonly EdgeSlip _slip = new();
    private bool _saidStuck;
    private string? _label;
    private long _labelUntil;
    private (double X, double Y) _stillAt;
    private long _stillSinceMs;
    private string? _prompt;
    private double _promptProgress;

    public HeadPointerDriver(GestureConfig config, IClock clock, ProfileStore store, Func<IReadOnlyList<ControlRef>> controls)
    {
        _config = config;
        _clock = clock;
        _store = store;
        _controls = controls;
        _yaw = new HeadSmoother(config.Pointer);
        _pitch = new HeadSmoother(config.Pointer);
        _snapper = new Snapper(config.Pointer);
        _dwell = new Dwell(config.Dwell);
        _cursor = new CursorMover(config.Pointer.RateHz);
        _yield = new MouseYield(config.Pointer.MouseYieldMs);
        _jitter = new JitterMeter(config.Performance);
        _profile = store.Load();
        FirstRun = _profile is null;
        Calibrated = _profile?.HeadCalibrated == true;
    }

    /// <summary>The cursor moves with the head ("pointer off" and the silent open mouth pause it).</summary>
    public volatile bool PointerOn = true;

    /// <summary>A program's set-up is open: the cursor stays where the user puts it, whatever <see cref="PointerOn"/> says.</summary>
    public volatile bool Held;

    /// <summary>Dwell clicks count ("dwell on").</summary>
    public volatile bool DwellOn;

    /// <summary>Block 10 is acting (the lane sets it from Block 8): the cursor is Block 10's.</summary>
    public volatile bool Frozen;

    /// <summary>A stored profile was found, or calibration made one.</summary>
    public bool Calibrated { get; private set; }

    /// <summary>No profile was saved before: the first run with the camera on this PC for this user (Step 4).</summary>
    public bool FirstRun { get; }

    /// <summary>The snapped control now (null: none).</summary>
    public ControlRef? Target => _snapper.Target;

    /// <summary>Where the head points now, screen pixels (null before the first face).</summary>
    public (int X, int Y)? Point => _point is { } p ? ((int)Math.Round(p.X), (int)Math.Round(p.Y)) : null;

    /// <summary>Where this last put the cursor: the mouse sampler leaves those positions out.</summary>
    public (int X, int Y)? CursorAt => _cursor.Last;

    /// <summary>A dwell click: the target, and how long it was held, ms. On the frame thread.</summary>
    public event Action<ControlRef, int>? DwellClicked;

    /// <summary>
    /// Calibration ended: the line for the user, whether it is a warning, whether a face was seen, and whether the
    /// head was calibrated. On the frame thread.
    /// </summary>
    public event Action<string, bool, bool, bool>? CalibrationEnded;

    /// <summary>The head points past an edge, for three seconds and further than the pointer can follow. Once until it has come back. On the frame thread.</summary>
    public event Action? Stuck;

    /// <summary>Each cursor move: when, where, the control there (Step 7 keeps them in the pointer history).</summary>
    public event Action<long, int, int, ControlRef?>? Moved;

    /// <summary>pointer.steadiness, while it runs: 0 to 1.</summary>
    public void Steady(double steadiness)
    {
        var pointer = _config.Pointer with { Steadiness = steadiness };
        _steadied = [new HeadSmoother(pointer), new HeadSmoother(pointer)];
    }

    /// <summary>The next face centres the pointer ("recenter", "pointer on").</summary>
    public void Recenter() => _recenter = true;

    /// <summary>Starts head calibration: the centre, then each corner.</summary>
    public void Calibrate() => _calibration = new HeadCalibration(_config.Calibration, _clock.NowMs);

    public bool Calibrating => _calibration is not null;

    /// <summary>Which of the dots, from 1.</summary>
    public int CalibrationPoint => (int)(_calibration?.Point ?? default) + 1;

    public double CalibrationProgress => _calibration?.Progress ?? 0;

    /// <summary>Ends it without a result: what was measured before stays. The dot goes with the next frame.</summary>
    public void StopCalibrating() => _calibration = null;

    /// <summary>Shows a fired gesture's name by the pointer for pointer.label_ms.</summary>
    public void ShowLabel(string label)
    {
        _label = label;
        _labelUntil = Environment.TickCount64 + _config.Pointer.LabelMs;
    }

    /// <summary>How long the pointer has moved less than face.click_still_ms (Step 5's clicks with no target).</summary>
    public long StillMs(long nowMs) => _point is null ? 0 : nowMs - _stillSinceMs;

    /// <summary>
    /// Gesture calibration's prompt (Step 5), shown in the middle of the screen with its progress; the cursor stays
    /// put meanwhile. Null ends it.
    /// </summary>
    public void ShowPrompt(string? text, double progress)
    {
        _prompt = text;
        _promptProgress = progress;
    }

    /// <summary>The camera went off: the dot and the outline go, the filters start again.</summary>
    public void CameraOff()
    {
        _yaw.Reset();
        _pitch.Reset();
        _snapper.Reset();
        _dwell.Reset();
        _slip.Reset();
        _calibration = null;
        _prompt = null;
        _overlay.Show(OverlayState.Empty);
    }

    /// <summary>Frame-to-cursor times since the last call, ms: p50 and p95 (null: no move).</summary>
    public (double? P50, double? P95) TakeLatency()
    {
        lock (_latencyGate)
        {
            var sorted = _latencies.Order().ToList();
            _latencies.Clear();
            return (VisionEngine.Percentile(sorted, 0.5), VisionEngine.Percentile(sorted, 0.95));
        }
    }

    /// <summary>The cursor's jitter at rest since the last call, px (median of the still seconds); null without one.</summary>
    public double? TakeJitter() => _jitter.Take();

    /// <summary>One frame's result (the frame thread).</summary>
    public void OnFrame(FrameResult result)
    {
        var screen = PrimaryScreen();
        if (result.Face is not { } face)
        {
            _dwell.Reset();
            // Nobody there at the end of a dot ends it, too. Until 24 Dec 2026 only a face did: then it measured for ever, and all gestures waited for its end.
            if (_calibration is { } without && without.Add(null, result.DoneTMs) && without.Done) EndCalibration(without);
            Show(screen, cameraFace: false);
            return;
        }
        if (_steadied is [var yaw1, var pitch1])
        {
            (_yaw, _pitch, _steadied) = (yaw1, pitch1, null);
        }
        var pose = face.Pose;
        if (_prompt is not null)
        {
            Show(screen, cameraFace: true);
            return;
        }
        if (_calibration is { } calibration)
        {
            if (calibration.Add(pose, result.DoneTMs) && calibration.Done) EndCalibration(calibration);
            Show(screen, cameraFace: true);
            return;
        }
        if (_profile is null || _recenter)
        {
            _profile = (_profile ?? HeadProfile.Default(_config.Calibration)).CentredOn(pose.Yaw, pose.Pitch);
            _recenter = false;
            _slip.Reset();
            _yaw.Reset();
            _pitch.Reset();
        }
        var yaw = _yaw.Filter(pose.Yaw, result.FrameTMs);
        var pitch = _pitch.Filter(pose.Pitch, result.FrameTMs);
        var dt = _lastFrameMs == 0 ? 0 : result.FrameTMs - _lastFrameMs;
        _lastFrameMs = result.FrameTMs;
        var now = _clock.NowMs;
        // The mouse moved by hand (or Block 10 moved the cursor): the head waits until it has been still mouse_yield_ms.
        var at = Cursor.Position();
        var waiting = _yield.Waiting(now, at, Frozen);
        if (!PointerOn || Held || Frozen || waiting)
        {
            if (waiting && at is { } held) _point = (held.X, held.Y);
            _dwell.Reset();
            Show(screen, cameraFace: true);
            return;
        }
        var point = _config.Pointer.Mode == "joystick"
            ? HeadMapper.Joystick(_profile, yaw, pitch, _point ?? screen.Centre, dt, screen, _config.Pointer.JoystickDeadZoneDeg, _config.Pointer.JoystickSpeed)
            : _slip.Update(HeadMapper.Absolute(_profile, yaw, pitch, screen, _config.Pointer.Margin), screen, now);
        var stuck = _slip.StuckMs(now);
        if (stuck == 0) _saidStuck = false;
        else if (stuck >= 3000 && !_saidStuck)
        {
            _saidStuck = true;
            Stuck?.Invoke();
        }
        var (x, y) = screen.Clamp(point.X, point.Y);
        _point = (x, y);
        if (Math.Sqrt((x - _stillAt.X) * (x - _stillAt.X) + (y - _stillAt.Y) * (y - _stillAt.Y)) > _config.Face.ClickStillPx)
        {
            _stillAt = (x, y);
            _stillSinceMs = now;
        }
        _jitter.Add(now, x, y);
        var target = _snapper.Update(x, y, _controls());
        var moved = _cursor.MoveTo(x, y);
        _yield.Put(_cursor.Last);
        if (moved)
        {
            lock (_latencyGate)
            {
                if (_latencies.Count < 10_000) _latencies.Add(_clock.NowMs - result.FrameTMs);
            }
            Moved?.Invoke(_clock.NowMs, x, y, target);
        }
        if (DwellOn && _dwell.Update(x, y, target, now) && target is not null)
        {
            DwellClicked?.Invoke(target, _config.Dwell.HoldMs);
        }
        else if (!DwellOn)
        {
            _dwell.Reset();
        }
        Show(screen, cameraFace: true);
    }

    private void EndCalibration(HeadCalibration calibration)
    {
        _calibration = null;
        if (calibration.Profile is { } made)
        {
            _profile = made with { Gestures = _profile?.Gestures ?? made.Gestures, Made = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
            Calibrated = true;
            _slip.Reset();
            _yaw.Reset();
            _pitch.Reset();
            try
            {
                _store.Save(_profile);
                CalibrationEnded?.Invoke("Head calibrated. The pointer follows your head.", false, true, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                CalibrationEnded?.Invoke($"Head calibrated for now; the profile was not saved ({e.Message}).", true, true, true);
            }
        }
        else
        {
            _recenter = _profile is null;
            CalibrationEnded?.Invoke($"Head calibration did not work: {calibration.Failed}. Say \"calibrate\" to try again.", true,
                calibration.Failed != HeadCalibration.NoFace, false);
        }
    }

    /// <summary>The profile now (for Step 5's gesture ranges).</summary>
    public HeadProfile? Profile => _profile;

    /// <summary>Replaces the profile and saves it (Step 5 adds gesture ranges).</summary>
    /// <remarks>Calibrated only if the head's part was calibrated (it has a date); gesture ranges alone do not make it so.</remarks>
    public void SaveProfile(HeadProfile profile)
    {
        _profile = profile;
        Calibrated = profile.HeadCalibrated;
        _store.Save(profile);
    }

    private void Show(ScreenArea screen, bool cameraFace)
    {
        if (_prompt is { } prompt)
        {
            var centre = Pixel(screen, (0.5, 0.5));
            _overlay.Show(new OverlayState(centre, null, 0, prompt, long.MaxValue, cameraFace, (centre, _promptProgress)));
            return;
        }
        if (_calibration is { } c)
        {
            _overlay.Show(new OverlayState(null, null, 0, null, 0, cameraFace, (Pixel(screen, HeadCalibration.Where(c.Point)), c.Progress)));
            return;
        }
        if (Held)
        {
            _overlay.Show(new OverlayState(null, null, 0, null, 0, cameraFace, null));
            return;
        }
        (int X, int Y)? cursor = PointerOn ? Point : null;
        var label = Environment.TickCount64 < _labelUntil ? _label : null;
        _overlay.Show(new OverlayState(cursor, PointerOn ? _snapper.Target?.Rect : null, DwellOn ? _dwell.Progress : 0, label, _labelUntil, cameraFace, null));
    }

    private static (int X, int Y) Pixel(ScreenArea screen, (double U, double V) at) =>
        ((int)(screen.X + at.U * screen.Width), (int)(screen.Y + at.V * screen.Height));

    private ScreenArea _screen;
    private long _screenReadMs;
    private bool _screenRead;

    /// <summary>The primary screen (the one at 0, 0), read again every 2 s (a resolution change, a dock).</summary>
    private ScreenArea PrimaryScreen()
    {
        var now = Environment.TickCount64;
        if (_screenRead && now - _screenReadMs < 2000) return _screen;
        _screenRead = true;
        _screenReadMs = now;
        var primary = Act.Platform.Windows.Displays.All()
            .FirstOrDefault(m => m.Bounds[0] <= 0 && m.Bounds[1] <= 0 && m.Bounds[0] + m.Bounds[2] > 0 && m.Bounds[1] + m.Bounds[3] > 0);
        _screen = primary is null ? new ScreenArea(0, 0, 1920, 1080) : new ScreenArea(primary.Bounds[0], primary.Bounds[1], primary.Bounds[2], primary.Bounds[3]);
        return _screen;
    }

    public void Dispose() => _overlay.Dispose();
}
