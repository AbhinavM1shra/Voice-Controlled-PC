using Assistant.Contracts;
using YamlDotNet.Core;

namespace Assistant.Vision;

/// <summary>What a face gesture does (Step 5); the wire names are gestures.yaml's.</summary>
public enum FaceAction { Click, RightClick, DoubleClick, TogglePointer, Listen, ScrollDown, ScrollUp }

/// <summary>One face gesture: gestures.yaml's definition with its hold from understand.yaml.</summary>
public sealed record FaceGestureDef(string Id, IReadOnlyList<string> Signal, double Neutral, double Max, FaceAction Action, string Label, string Prompt, int HoldMs)
{
    public const string HeadRoll = "head_roll";

    /// <summary>A head tilt: degrees of roll, not blendshape scores.</summary>
    public bool IsRoll => Signal is [HeadRoll];

    /// <summary>A head tilt scrolls again while held; every other gesture fires once a hold.</summary>
    public bool Repeats => Action is FaceAction.ScrollDown or FaceAction.ScrollUp;

    /// <summary>Clicks need a target, or a pointer that was still.</summary>
    public bool Clicks => Action is FaceAction.Click or FaceAction.RightClick or FaceAction.DoubleClick;

    /// <summary>The signal in this frame: the blendshapes' mean, or the head's roll.</summary>
    public double Raw(FaceObservation face)
    {
        if (IsRoll) return face.Pose.Roll;
        if (face.Blendshapes.Length == 0) return Neutral;
        var sum = 0.0;
        foreach (var name in Signal) sum += face.Blendshape(name);
        return sum / Signal.Count;
    }

    /// <summary>0 at rest, 1 at the user's fullest (the calibrated range if usable, else gestures.yaml's).</summary>
    public double Value(double raw, GestureRange? calibrated, double minRange)
    {
        var (neutral, max) = calibrated is { } range && Usable(range, minRange) ? (range.Neutral, range.Max) : (Neutral, Max);
        var span = max - neutral;
        return Math.Abs(span) < 1e-9 ? 0 : (raw - neutral) / span;
    }

    /// <summary>
    /// A calibrated range the user can make: at least calibration.min_gesture_range (head tilts: in 30-degree units)
    /// and the same way as gestures.yaml's.
    /// </summary>
    public bool Usable(GestureRange range, double minRange)
    {
        var span = range.Max - range.Neutral;
        var least = minRange * (IsRoll ? 30 : 1);
        return Math.Abs(span) >= least && Math.Sign(span) == Math.Sign(Max - Neutral);
    }

    public static string Wire(FaceAction action) => action switch
    {
        FaceAction.Click => "click",
        FaceAction.RightClick => "right_click",
        FaceAction.DoubleClick => "double_click",
        FaceAction.TogglePointer => "toggle_pointer",
        FaceAction.Listen => "listen",
        FaceAction.ScrollDown => "scroll_down",
        _ => "scroll_up",
    };
}

/// <summary>data/gestures.yaml face_gestures with understand.yaml gesture.face.hold_ms.</summary>
public static class FaceGestureSet
{
    public static IReadOnlyList<FaceGestureDef> Load(FaceConfig config, string? path = null) =>
        Parse(File.ReadAllText(path ?? VisionPhrases.DefaultPath()), config);

    public static IReadOnlyList<FaceGestureDef> Parse(string yaml, FaceConfig config)
    {
        GesturesYaml dto;
        try
        {
            dto = VisionPhrases.Yaml.Deserialize<GesturesYaml>(yaml) ?? new GesturesYaml();
        }
        catch (YamlException e)
        {
            throw new InvalidDataException($"gestures.yaml: {e.InnerException?.Message ?? e.Message}", e);
        }
        var defs = new List<FaceGestureDef>();
        foreach (var (id, g) in dto.FaceGestures ?? [])
        {
            var action = Enum.GetValues<FaceAction>().FirstOrDefault(a => FaceGestureDef.Wire(a) == g.Action) is var a && FaceGestureDef.Wire(a) == g.Action
                ? a
                : throw new InvalidDataException($"gestures.yaml face_gestures.{id}.action: '{g.Action}' is not one of {string.Join(", ", Enum.GetValues<FaceAction>().Select(FaceGestureDef.Wire))}.");
            if (g.Signal.Count == 0) throw new InvalidDataException($"gestures.yaml face_gestures.{id}: no signal.");
            foreach (var name in g.Signal)
            {
                if (name != FaceGestureDef.HeadRoll && !FaceModel.BlendshapeNames.Contains(name))
                    throw new InvalidDataException($"gestures.yaml face_gestures.{id}.signal: '{name}' is not a blendshape or head_roll.");
            }
            if (g.Signal.Contains(FaceGestureDef.HeadRoll) && g.Signal.Count > 1) throw new InvalidDataException($"gestures.yaml face_gestures.{id}.signal: head_roll goes alone.");
            if (Math.Abs(g.Max - g.Neutral) < 1e-6) throw new InvalidDataException($"gestures.yaml face_gestures.{id}: max equals neutral.");
            if (!config.HoldMs.TryGetValue(id, out var hold)) throw new InvalidDataException($"understand.yaml gesture.face.hold_ms has no {id} (gestures.yaml face_gestures).");
            defs.Add(new FaceGestureDef(id, [.. g.Signal], g.Neutral, g.Max, action, g.Label.Length > 0 ? g.Label : id, g.Prompt.Length > 0 ? g.Prompt : id, hold));
        }
        foreach (var id in config.HoldMs.Keys.Where(k => defs.All(d => d.Id != k)))
            throw new InvalidDataException($"understand.yaml gesture.face.hold_ms.{id} is not a gesture in gestures.yaml face_gestures.");
        return defs;
    }
}

/// <summary>A face gesture held long enough: it fired, or why not.</summary>
/// <param name="Peak">The highest value while held, a fraction of the user's range.</param>
/// <param name="Repeat">A head tilt held on, scrolling again.</param>
public sealed record FaceGestureEvent(FaceGestureDef Gesture, GestureOutcome Outcome, GestureSuppressed? Reason, double Peak, int HeldMs, double Confidence, bool Repeat);

/// <summary>
/// The face gestures' state machines (Step 5), one per gesture: idle, then above face.enter of the user's range it
/// is held; below face.exit before hold_ms it is idle again; after hold_ms it fires (or is suppressed, said once)
/// and waits to fall below face.exit. After any fire, face.refractory_ms of nothing (suppressed: refractory); a
/// tilt held on fires again every face.scroll_every_ms. Arming (<see cref="WhyNot"/>) is checked when it fires.
/// </summary>
public sealed class FaceGestures(IReadOnlyList<FaceGestureDef> gestures, FaceConfig face, CalibrationConfig calibration)
{
    private enum Phase { Idle, Holding, Repeating, WaitExit }

    private sealed class Track
    {
        public Phase Phase;
        public long SinceMs;
        public long LastFireMs;
        public double Peak;
    }

    private readonly Track[] _tracks = [.. gestures.Select(_ => new Track())];
    private long _lastFireMs = long.MinValue / 4;

    public IReadOnlyList<FaceGestureDef> Gestures => gestures;

    /// <summary>The user's calibrated ranges, by gesture id (null: gestures.yaml's).</summary>
    public IReadOnlyDictionary<string, GestureRange>? Ranges { get; set; }

    /// <summary>The value (0 rest, 1 fullest) of each gesture last frame, for the console.</summary>
    public double[] Values { get; } = new double[gestures.Count];

    public void Reset()
    {
        foreach (var t in _tracks) t.Phase = Phase.Idle;
        Array.Clear(Values);
    }

    /// <summary>
    /// Why gestures may not fire now (null: armed): gestures off, no face, two faces, the face turned away or
    /// not clearly a face, speech now or in the last face.quiet_after_speech_ms, or the user's own keyboard or mouse in
    /// the last face.quiet_after_input_ms (Step 9; <paramref name="sinceInputMs"/>: since then, null: none seen).
    /// </summary>
    /// <param name="away">The face is turned away, as <see cref="FaceAttention"/> sees it; null: only this frame counts.</param>
    public static GestureSuppressed? WhyNot(FaceObservation? observed, FaceConfig config, bool gesturesOn, bool speaking, long? sinceInputMs = null, bool? away = null)
    {
        if (!gesturesOn) return GestureSuppressed.GesturesOff;
        if (observed is not { } f) return GestureSuppressed.NoFace;
        if (f.Faces > 1) return GestureSuppressed.TwoFaces;
        if (f.Presence < config.MinPresence || (away ?? f.Pose.Turned >= config.MaxTurnDeg)) return GestureSuppressed.FaceTurnedAway;
        if (speaking) return GestureSuppressed.Speaking;
        if (sinceInputMs < config.QuietAfterInputMs) return GestureSuppressed.UserInput;
        return null;
    }

    /// <summary>A fired gesture's confidence: face.confidence_low at enter to confidence_high at the user's fullest.</summary>
    public double Confidence(double peak) =>
        face.ConfidenceLow + (face.ConfidenceHigh - face.ConfidenceLow) * Math.Clamp((peak - face.Enter) / (1 - face.Enter), 0, 1);

    /// <summary>One frame (null: no face). The gestures that fired or were suppressed this frame.</summary>
    public List<FaceGestureEvent> Update(FaceObservation? observed, GestureSuppressed? whyNot, long tMs) => Update(observed, _ => whyNot, tMs);

    /// <summary>The same, when it depends on when the gesture began why it may not fire.</summary>
    /// <param name="whyNotSince">Why a gesture that began at this time may not fire now; null: it may.</param>
    public List<FaceGestureEvent> Update(FaceObservation? observed, Func<long, GestureSuppressed?> whyNotSince, long tMs)
    {
        var events = new List<FaceGestureEvent>();
        for (var i = 0; i < gestures.Count; i++)
        {
            var g = gestures[i];
            var t = _tracks[i];
            GestureRange? range = Ranges is { } r && r.TryGetValue(g.Id, out var found) ? found : null;
            var v = observed is null ? 0 : g.Value(g.Raw(observed), range, calibration.MinGestureRange);
            Values[i] = v;
            switch (t.Phase)
            {
                case Phase.Idle:
                    if (v >= face.Enter)
                    {
                        t.Phase = Phase.Holding;
                        t.SinceMs = tMs;
                        t.Peak = v;
                    }
                    break;
                case Phase.Holding:
                    t.Peak = Math.Max(t.Peak, v);
                    if (v < face.Exit)
                    {
                        t.Phase = Phase.Idle;
                        break;
                    }
                    if (tMs - t.SinceMs < g.HoldMs) break;
                    var held = (int)(tMs - t.SinceMs);
                    // A range that was measured too small only means that the measuring went wrong, for example because the user was late: then
                    // the usual range counts, and who gets that far can make the gesture (27 Dec 2026: eyebrows and smile never worked after it).
                    // Only when the face at rest already looks like it, nothing can tell the two apart.
                    var reason = whyNotSince(t.SinceMs)
                        ?? (range is { } made && !g.Usable(made, calibration.MinGestureRange) && g.Value(made.Neutral, null, calibration.MinGestureRange) >= face.Exit ? GestureSuppressed.NotCalibrated : (GestureSuppressed?)null)
                        ?? (tMs - _lastFireMs < face.RefractoryMs ? GestureSuppressed.Refractory : (GestureSuppressed?)null);
                    if (reason is null)
                    {
                        events.Add(new FaceGestureEvent(g, GestureOutcome.Fired, null, Round(t.Peak), held, Round(Confidence(t.Peak)), false));
                        _lastFireMs = tMs;
                        t.LastFireMs = tMs;
                        t.Phase = g.Repeats ? Phase.Repeating : Phase.WaitExit;
                        // One expression, one gesture: the others being held wait for their own exit.
                        for (var j = 0; j < _tracks.Length; j++)
                        {
                            if (j != i && _tracks[j].Phase == Phase.Holding) _tracks[j].Phase = Phase.WaitExit;
                        }
                    }
                    else
                    {
                        events.Add(new FaceGestureEvent(g, GestureOutcome.Suppressed, reason, Round(t.Peak), held, 0, false));
                        t.Phase = Phase.WaitExit;
                    }
                    break;
                case Phase.Repeating:
                    t.Peak = Math.Max(t.Peak, v);
                    if (v < face.Exit)
                    {
                        t.Phase = Phase.Idle;
                        break;
                    }
                    if (tMs - t.LastFireMs < face.ScrollEveryMs) break;
                    if (whyNotSince(tMs) is { } stop)
                    {
                        events.Add(new FaceGestureEvent(g, GestureOutcome.Suppressed, stop, Round(t.Peak), (int)(tMs - t.SinceMs), 0, true));
                        t.Phase = Phase.WaitExit;
                        break;
                    }
                    events.Add(new FaceGestureEvent(g, GestureOutcome.Fired, null, Round(t.Peak), (int)(tMs - t.SinceMs), Round(Confidence(t.Peak)), true));
                    _lastFireMs = tMs;
                    t.LastFireMs = tMs;
                    break;
                case Phase.WaitExit:
                    if (v < face.Exit) t.Phase = Phase.Idle;
                    break;
            }
        }
        return events;
    }

    private static double Round(double value) => Math.Round(Math.Max(0, value), 3);
}

/// <summary>
/// Gesture calibration (Step 5), after the head's: each face gesture calibration.gesture_repeats times, each time
/// calibration.gesture_rest_ms at rest (its median is the neutral) and gesture_make_ms making it (its fullest tenth
/// is the maximum). The ranges are the means over the repeats; a range the user cannot make is kept but not used
/// (<see cref="FaceGestureDef.Usable"/>): that gesture is listed as skipped.
/// </summary>
public sealed class GestureCalibration
{
    private readonly IReadOnlyList<FaceGestureDef> _gestures;
    private readonly CalibrationConfig _config;
    private readonly List<double> _samples = [];
    private readonly Dictionary<string, List<(double Neutral, double Max)>> _taken = [];
    private long _stepStartMs;
    private int _step;
    private int _seen;

    public GestureCalibration(IReadOnlyList<FaceGestureDef> gestures, CalibrationConfig config, long startMs)
    {
        _gestures = gestures;
        _config = config;
        _stepStartMs = startMs;
        Done = gestures.Count == 0;
    }

    /// <summary>The ones it asks for.</summary>
    public IReadOnlyList<FaceGestureDef> Gestures => _gestures;

    private int Steps => _gestures.Count * _config.GestureRepeats * 2;

    private FaceGestureDef Gesture => _gestures[Math.Min(_step / (_config.GestureRepeats * 2), _gestures.Count - 1)];

    private bool Resting => _step % 2 == 0;

    public bool Done { get; private set; }

    /// <summary>The face should be at rest now.</summary>
    public bool Rests => !Done && Resting;

    /// <summary>How often the gesture that is asked for now has been made.</summary>
    public int Made => Done ? _config.GestureRepeats : _step % (_config.GestureRepeats * 2) / 2;

    /// <summary>What to do now, for the bar and the overlay.</summary>
    public string Prompt => Done ? "" : Resting
        ? $"Relax your face. Next: {Gesture.Prompt.ToLowerInvariant()}."
        : $"{Gesture.Prompt} ({_step % (_config.GestureRepeats * 2) / 2 + 1} of {_config.GestureRepeats}).";

    /// <summary>0-1 through this step.</summary>
    public double Progress { get; private set; }

    public Dictionary<string, GestureRange> Ranges { get; } = new(StringComparer.Ordinal);

    public List<string> Skipped { get; } = [];

    /// <summary>"No face was seen" when fewer than a third of the frames had a face.</summary>
    public string? Failed { get; private set; }

    /// <summary>One frame (null: no face). True when the step changed (a new prompt) or calibration ended.</summary>
    public bool Add(FaceObservation? face, long tMs)
    {
        if (Done) return false;
        var length = Resting ? _config.GestureRestMs : _config.GestureMakeMs;
        var into = tMs - _stepStartMs;
        // The first 40% of a step is for getting there: only the rest is measured.
        if (into >= length * 0.4)
        {
            _seen++;
            if (face is not null) _samples.Add(Gesture.Raw(face));
        }
        Progress = Math.Clamp(into / (double)length, 0, 1);
        if (Progress < 1) return false;
        var g = Gesture;
        if (_samples.Count * 3 < Math.Max(3, _seen))
        {
            Done = true;
            Failed = "no face was seen";
            return true;
        }
        if (Resting)
        {
            (_taken.TryGetValue(g.Id, out var list) ? list : _taken[g.Id] = []).Add((HeadCalibration.Median(_samples), double.NaN));
        }
        else
        {
            var sorted = _samples.Order().ToList();
            var towardsMax = g.Max > g.Neutral;
            var peak = towardsMax ? sorted[(int)Math.Floor((sorted.Count - 1) * 0.9)] : sorted[(int)Math.Ceiling((sorted.Count - 1) * 0.1)];
            var list = _taken[g.Id];
            list[^1] = (list[^1].Neutral, peak);
        }
        _samples.Clear();
        _seen = 0;
        _stepStartMs = tMs;
        Progress = 0;
        _step++;
        if (_step < Steps) return true;
        Done = true;
        foreach (var gesture in _gestures)
        {
            var taken = _taken[gesture.Id];
            var range = new GestureRange(Math.Round(taken.Average(x => x.Neutral), 4), Math.Round(taken.Average(x => x.Max), 4));
            Ranges[gesture.Id] = range;
            if (!gesture.Usable(range, _config.MinGestureRange)) Skipped.Add(gesture.Id);
        }
        return true;
    }
}
