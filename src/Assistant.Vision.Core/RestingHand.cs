namespace Assistant.Vision;

/// <summary>
/// One finger up scrolls, and a hand at rest can look like that: at the cheek, or at the chin with one finger along it (27 Dec 2026: 199 steps up in 19 seconds,
/// beginning 0.7 s after the camera had opened, while the pointer did not move). Two things show it: the finger is at the face, or the hand was there already
/// when the camera began to see and has not moved since. Pure: one frame at a time.
/// </summary>
public sealed class RestingHand
{
    /// <summary>A hand that is there within this time after the camera began was not raised for it.</summary>
    private const int FromTheStartMs = 700;

    /// <summary>It has moved when its palm is this many palm sizes from where it was.</summary>
    private const double Moved = 0.5;

    private long _lastMs = long.MinValue / 4, _sinceMs;
    private (double X, double Y)? _was;
    private bool _atFace;

    /// <summary>The hand rests, so one finger of it is no pointing.</summary>
    public bool Rests { get; private set; }

    /// <summary>Why, for the log: "at the face", "there from the start".</summary>
    public string Why { get; private set; } = "";

    public bool Update(HandObservation? hand, FaceObservation? face, long tMs)
    {
        // The camera has just opened, or was off for a while.
        if (tMs - _lastMs > 1500) (_sinceMs, _was) = (tMs, null);
        _lastMs = tMs;
        if (hand is null || hand.Landmarks.Length < 63)
        {
            if (tMs - _sinceMs > FromTheStartMs) _was = null; // the next one was raised
            (Rests, Why, _atFace) = (false, "", false);
            return false;
        }
        var (x, y, size) = Fingers.Palm(hand.Landmarks);
        if (tMs - _sinceMs <= FromTheStartMs) _was ??= (x, y);
        if (_was is { } was && Math.Sqrt((x - was.X) * (x - was.X) + (y - was.Y) * (y - was.Y)) > Moved * Math.Max(1, size)) _was = null;
        // The tip of the index finger. Once there, it has to go a little further away to be free again.
        _atFace = At(face, hand.Landmarks[8 * 3], hand.Landmarks[8 * 3 + 1], _atFace ? 0.22 : 0.08);
        (Rests, Why) = _atFace ? (true, "at the face") : _was is not null ? (true, "there from the start") : (false, "");
        return Rests;
    }

    private static bool At(FaceObservation? face, float x, float y, double around)
    {
        if (face is null || face.Landmarks.Length < FaceModel.Landmarks * 3) return false;
        var (left, top, right, bottom) = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        for (var i = 0; i < FaceModel.Landmarks * 3; i += 3)
        {
            (left, right) = (Math.Min(left, face.Landmarks[i]), Math.Max(right, face.Landmarks[i]));
            (top, bottom) = (Math.Min(top, face.Landmarks[i + 1]), Math.Max(bottom, face.Landmarks[i + 1]));
        }
        var (width, height) = (right - left, bottom - top);
        return width > 1 && x >= left - around * width && x <= right + around * width && y >= top - around * height && y <= bottom + around * height;
    }
}

/// <summary>
/// When scrolling with one finger is over though the finger still points (27 Dec 2026): the page no longer moves, so it is at its end or nothing there scrolls;
/// or it has gone on for so long that nobody is reading. Then the hand has to come down first. Pure; the pictures of the window are only compared.
/// </summary>
/// <param name="longestMs">hands.scroll_longest_ms.</param>
public sealed class ScrollEnds(int longestMs)
{
    /// <summary>So long nothing moves, and so many steps were made meanwhile.</summary>
    private const int StillMs = 1200, StillSteps = 4;

    /// <summary>Of the picture's points; a caret that blinks is far less, and one line of text far more.</summary>
    private const double Changed = 0.004;

    private long _lastMs = long.MinValue / 4, _beganMs;
    private long? _stillSinceMs;
    private int _stepsSince;
    private byte[]? _seen;
    private bool _up;

    /// <summary>"at its end" or "too long"; empty: it goes on.</summary>
    public string Over { get; private set; } = "";

    /// <summary>One step of scrolling is to be made. False: not any more.</summary>
    public bool Step(bool up, long tMs)
    {
        // The finger was away, or points the other way now.
        if (tMs - _lastMs > 700 || up != _up) (_beganMs, _stillSinceMs, _stepsSince, _seen, Over, _up) = (tMs, null, 0, null, "", up);
        _lastMs = tMs;
        _stepsSince++;
        if (Over.Length == 0 && tMs - _beganMs > longestMs) Over = "too long";
        return Over.Length == 0;
    }

    /// <summary>What the window looks like after a step (null: it can't be seen).</summary>
    public void Look(byte[]? picture, long tMs)
    {
        if (picture is null || Over.Length > 0) return;
        if (_seen is not { } before || before.Length != picture.Length || Differs(before, picture))
        {
            (_seen, _stillSinceMs, _stepsSince) = (picture, tMs, 0);
            return;
        }
        if (_stillSinceMs is { } since && tMs - since >= StillMs && _stepsSince >= StillSteps) Over = "at its end";
    }

    private static bool Differs(byte[] a, byte[] b)
    {
        var count = 0;
        for (var i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > 10) count++;
        return count > Changed * a.Length;
    }
}
