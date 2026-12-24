using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>What the pages of a program's own set-up have measured.</summary>
public enum Measuring
{
    Nothing,

    /// <summary>Where the head points, at five dots.</summary>
    Head,

    /// <summary>How far one gesture of the face goes.</summary>
    Face,
}

/// <summary>Why measuring came to nothing.</summary>
public enum MeasureProblem
{
    None,

    /// <summary>No face was seen.</summary>
    NoFace,

    /// <summary>The head turned too little, or the gesture was too small to be used.</summary>
    TooSmall,

    /// <summary>It can't be measured: that gesture is off, or there is no camera for faces.</summary>
    NotThere,
}

/// <summary>How far measuring is, for a page that shows it.</summary>
/// <param name="Point">Which of the five dots, from 1.</param>
/// <param name="Progress">Through this dot, or this moment of the gesture: 0 to 1.</param>
/// <param name="Rests">The gesture: the face should be at rest now.</param>
/// <param name="Times">The gesture: how often it has been made already.</param>
/// <param name="Level">The gesture: how far it is made now, 0 to 1.</param>
public sealed record MeasureNow(Measuring What, int Point = 1, double Progress = 0, bool Rests = true, int Times = 0, double Level = 0, bool IsDone = false, MeasureProblem Problem = MeasureProblem.None);

/// <summary>
/// Set-up on the pages of the program around it (24 Dec 2026). The measuring is the one that "calibrate" does; only the screen that says what to do is the
/// program's, and it is one thing at a time. Of the lane's own drawing only the five dots stay: they have to be in the corners of the real screen.
/// </summary>
public sealed partial class VisionLane
{
    private volatile bool _guided;
    private volatile Measuring _measuring;
    private MeasureNow? _lastMeasure;
    private long _measureToldMs;

    /// <summary>
    /// The program's set-up is open: nothing is measured by itself, the pointer stays where it is, and no gesture does anything. It only says which one was made
    /// (<see cref="GestureMade"/>). Any thread.
    /// </summary>
    public bool Guided
    {
        get => _guided;
        set
        {
            if (_guided == value) return;
            if (!value) Measure(Measuring.Nothing);
            _guided = value;
            if (value)
            {
                // The first run would begin with all of it as soon as the camera is open.
                (_firstRunAsked, _calibrateWhenOpen) = (true, false);
            }
            if (_head is { } head) head.Held = value;
            _log.Write(Session(VisionEvent.Change, value ? "set-up opened" : "set-up closed"));
        }
    }

    /// <summary>Several times a second while something is measured, and once at its end. On the frame thread.</summary>
    public event Action<MeasureNow>? Measured;

    /// <summary>A gesture was made while set-up is open: what it would do, as "scroll_up". On the frame thread.</summary>
    public event Action<string>? GestureMade;

    /// <summary>Begins to measure one thing, or stops. What was measured before stays. Only while <see cref="Guided"/>. Any thread.</summary>
    /// <param name="gesture">The gesture of the face: "raise_eyebrows".</param>
    public void Measure(Measuring what, string? gesture = null)
    {
        if (!_guided) return;
        if (_measuring != Measuring.Nothing || what == Measuring.Nothing)
        {
            _measuring = Measuring.Nothing;
            _gestureCalibration = null;
            _head?.StopCalibrating();
        }
        _lastMeasure = null;
        if (what == Measuring.Nothing) return;
        var definition = what == Measuring.Face ? _faces?.Gestures.FirstOrDefault(g => g.Id == gesture) : null;
        if (_head is not { } head || what == Measuring.Face && definition is null)
        {
            Measured?.Invoke(new MeasureNow(what, IsDone: true, Problem: MeasureProblem.NotThere));
            return;
        }
        if (what == Measuring.Head) head.Calibrate();
        else
        {
            _faces!.Reset();
            _gestureCalibration = new GestureCalibration([definition!], _config.Calibration, _clock.NowMs);
        }
        _measuring = what;
        _log.Write(Session(VisionEvent.Change, $"set-up measures {(what == Measuring.Head ? "the head" : gesture)}"));
    }

    /// <summary>One frame while something is measured.</summary>
    private void TellMeasure(FrameResult result)
    {
        if (!_guided) return;
        var now = _measuring switch
        {
            Measuring.Head when _head is { Calibrating: true } head => new MeasureNow(Measuring.Head, head.CalibrationPoint, head.CalibrationProgress),
            Measuring.Face when _gestureCalibration is { Done: false } face => new MeasureNow(Measuring.Face, 1, face.Progress, face.Rests, face.Made,
                result.Face is { } seen ? Math.Clamp(face.Gestures[0].Value(face.Gestures[0].Raw(seen), null, _config.Calibration.MinGestureRange), 0, 1) : 0),
            _ => null,
        };
        if (now is null) return;
        // Ten a second are enough for a page, but a new dot is told at once.
        var ms = _clock.NowMs;
        if (_lastMeasure is { } last && last.Point == now.Point && last.Rests == now.Rests && last.Times == now.Times && ms - _measureToldMs < 100) return;
        (_lastMeasure, _measureToldMs) = (now, ms);
        Measured?.Invoke(now);
    }

    /// <summary>It has ended by itself. True: it was the program's, so nothing else follows.</summary>
    private bool MeasureEnded(MeasureProblem problem)
    {
        if (!_guided || _measuring == Measuring.Nothing) return false;
        var what = _measuring;
        _measuring = Measuring.Nothing;
        Measured?.Invoke(new MeasureNow(what, what == Measuring.Head ? HeadCalibration.Points : 1, 1, Times: _config.Calibration.GestureRepeats, IsDone: true, Problem: problem));
        return true;
    }

    /// <summary>A gesture that would do something now. True: set-up is open, so it is only told.</summary>
    private bool IsOnlyShown(string action)
    {
        if (!_guided) return false;
        GestureMade?.Invoke(action);
        return true;
    }
}
