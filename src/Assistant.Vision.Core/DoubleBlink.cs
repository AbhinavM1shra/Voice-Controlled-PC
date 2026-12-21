using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>gesture.face.double_blink (21 Dec 2026): two quick blinks click where the pointer is.</summary>
public sealed record DoubleBlinkConfig
{
    /// <summary>Off: blinks do nothing.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// The eyes are closed when eyeBlinkLeft and eyeBlinkRight average this much above the eyes at rest (the median of
    /// the last <see cref="BaselineMs"/>) ...
    /// </summary>
    public double Rise { get; init; } = 0.3;

    /// <summary>... and at least this. 18 Dec 2026 recording: ordinary blinks peaked at 0.2-0.6, the eyes at rest 0.05-0.15.</summary>
    public double Min { get; init; } = 0.4;

    /// <summary>They are open again below this much above rest.</summary>
    public double OpenRise { get; init; } = 0.15;

    /// <summary>A blink is closed at most this long; longer is the eyes resting, not a blink.</summary>
    public int MaxClosedMs { get; init; } = 500;

    /// <summary>The second blink starts at most this long after the first one ends.</summary>
    public int MaxGapMs { get; init; } = 600;

    /// <summary>The eyes at rest: the median of this long.</summary>
    public int BaselineMs { get; init; } = 2000;

    internal void Check()
    {
        GestureConfig.Unit(Rise, "face.double_blink.rise");
        GestureConfig.Unit(Min, "face.double_blink.min");
        GestureConfig.Unit(OpenRise, "face.double_blink.open_rise");
        if (OpenRise >= Rise) throw new InvalidDataException("understand.yaml gesture.face.double_blink.open_rise must be below rise.");
        GestureConfig.Positive(MaxClosedMs, "face.double_blink.max_closed_ms");
        GestureConfig.Positive(MaxGapMs, "face.double_blink.max_gap_ms");
        GestureConfig.Positive(BaselineMs, "face.double_blink.baseline_ms");
    }
}

/// <summary>
/// The double blink (21 Dec 2026): both eyes closed and opened twice, quickly, is a click at the pointer, as raising the
/// eyebrows is. One blink is nothing, and so is a slow pair or eyes closed for longer. Measured against the eyes at rest
/// (their median over the last second or two), since looking down or up lowers or raises the lids. It fires as the eyes
/// open after the second blink, then nothing for face.refractory_ms. Not calibrated.
/// </summary>
public sealed class DoubleBlink(DoubleBlinkConfig config, FaceConfig face)
{
    public const string Id = "double_blink";

    /// <summary>A fired click's confidence, as a hand gesture's: clear enough for Block 9 to run a click without asking.</summary>
    public const double Confidence = 0.95;

    /// <summary>What it is to the rest of the lane: a click, at the snapped control or the still pointer.</summary>
    public static FaceGestureDef Def { get; } = new(Id, ["eyeBlinkLeft", "eyeBlinkRight"], 0, 1, FaceAction.Click, "Click", "Blink twice", 0);

    private readonly Queue<(long TMs, double Value)> _rest = new();
    private long? _closedSince;
    private double _peak;
    private long? _firstEndedMs;
    private long _lastFireMs = long.MinValue / 4;

    /// <summary>The eyes now, 0 open to 1 closed (both eyes' mean), for the console.</summary>
    public double Value { get; private set; }

    /// <summary>The eyes at rest, as the closed and open lines are measured from.</summary>
    public double Rest { get; private set; }

    public void Reset()
    {
        _rest.Clear();
        _closedSince = null;
        _firstEndedMs = null;
        Value = 0;
    }

    /// <summary>One frame (null: no face, or no blendshapes). The click, fired or held back, when the second blink ends.</summary>
    public FaceGestureEvent? Update(FaceObservation? observed, GestureSuppressed? whyNot, long tMs)
    {
        if (!config.Enabled) return null;
        if (observed is not { Blendshapes.Length: > 0 } f)
        {
            Reset();
            return null;
        }
        var v = (f.Blendshape("eyeBlinkLeft") + f.Blendshape("eyeBlinkRight")) / 2.0;
        Value = v;
        if (_closedSince is not { } since)
        {
            Rest = Median(tMs);
            if (_rest.Count >= 3 && v >= Math.Max(config.Min, Rest + config.Rise))
            {
                _closedSince = tMs;
                _peak = v;
                if (_firstEndedMs is { } ended && tMs - ended > config.MaxGapMs) _firstEndedMs = null;
                return null;
            }
            _rest.Enqueue((tMs, v));
            return null;
        }
        _peak = Math.Max(_peak, v);
        if (v >= Rest + config.OpenRise)
        {
            if (tMs - since > config.MaxClosedMs) _firstEndedMs = null; // eyes resting, not a blink
            return null;
        }
        _closedSince = null;
        if (tMs - since > config.MaxClosedMs)
        {
            _firstEndedMs = null;
            return null;
        }
        if (_firstEndedMs is not { } first || since - first > config.MaxGapMs)
        {
            _firstEndedMs = tMs;
            return null;
        }
        _firstEndedMs = null;
        var held = (int)(tMs - first);
        var peak = Math.Round(Math.Clamp(_peak, 0, 1), 3);
        var reason = whyNot ?? (tMs - _lastFireMs < face.RefractoryMs ? GestureSuppressed.Refractory : (GestureSuppressed?)null);
        if (reason is not null) return new FaceGestureEvent(Def, GestureOutcome.Suppressed, reason, peak, held, 0, false);
        _lastFireMs = tMs;
        return new FaceGestureEvent(Def, GestureOutcome.Fired, null, peak, held, Confidence, false);
    }

    private double Median(long tMs)
    {
        while (_rest.Count > 0 && tMs - _rest.Peek().TMs > config.BaselineMs) _rest.Dequeue();
        if (_rest.Count == 0) return 0;
        var sorted = _rest.Select(r => r.Value).Order().ToList();
        return sorted[sorted.Count / 2];
    }
}
