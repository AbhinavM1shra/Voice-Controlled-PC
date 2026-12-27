namespace Assistant.Vision;

/// <summary>
/// Whether a face gesture is meant for the PC (27 Dec 2026, Krish raised his eyebrows six times and it never clicked). Two things were judged at the moment
/// a gesture was complete, which is too late. (1) Who raises the eyebrows leans the head back: in a recording it went from 7 to 41 degrees with the
/// eyebrows, over the 30 that count as "turned away". So the turn counts from just before the gesture. The other way round it is stricter: in the
/// recordings heads that turned back to the camera from 50 or 70 degrees looked like raised eyebrows. (2) Any voice in the room held gestures back. Now it
/// is the user's own speech, which the camera can tell: the mouth moves. Pure: one frame at a time, the time comes from outside.
/// </summary>
public sealed class FaceAttention(FaceConfig config)
{
    private const int KeptMs = 2500;

    // Of the mouth's 25 scores the ones that move with speech; a smile or a grin moves others.
    private static readonly int[] Mouth = [.. ((string[])["jawOpen", "mouthFunnel", "mouthPucker", "mouthLowerDownLeft", "mouthUpperUpLeft", "mouthRollLower", "mouthPressLeft", "mouthClose"])
        .Select(name => Array.IndexOf(FaceModel.BlendshapeNames, name))];

    private readonly List<(long TMs, double Turned, double Near, float[] Mouth)> _frames = [];

    /// <param name="rest">How the user holds the head when they look at the middle of the screen; null: not known.</param>
    public void Add(FaceObservation? face, (double Yaw, double Pitch)? rest, long tMs)
    {
        _frames.RemoveAll(f => tMs - f.TMs > KeptMs || f.TMs > tMs);
        if (face is null) return;
        var turned = (double)face.Pose.Turned;
        // With the camera on a PC that stands to the side, the face is always turned: then what counts is how far from there.
        var near = rest is { } r ? Math.Min(turned, Between(face.Pose.Yaw, face.Pose.Pitch, r.Yaw, r.Pitch)) : turned;
        _frames.Add((tMs, turned, near, face.Blendshapes.Length == 0 ? [] : [.. Mouth.Select(i => face.Blendshapes[i])]));
    }

    /// <summary>The face was turned away just before <paramref name="sinceMs"/>, when the gesture began; or it is now, much further than a raised head.</summary>
    public bool Away(long sinceMs)
    {
        if (_frames.Count == 0) return true;
        var now = _frames[^1];
        if (now.Near >= config.MaxTurnMadeDeg || now.Turned >= config.MaxTurnCameraDeg) return true;
        var before = _frames.Where(f => f.TMs >= sinceMs - 600 && f.TMs <= sinceMs - 300).Select(f => f.Near).ToList();
        // The face has only just come into view: there is only this moment to go by.
        return (before.Count == 0 ? now.Near : before.Max()) >= config.MaxTurnDeg;
    }

    /// <summary>The user's own mouth moved as in speech, just before <paramref name="sinceMs"/>. True also when that can't be told.</summary>
    public bool Spoke(long sinceMs)
    {
        var before = _frames.Where(f => f.TMs >= sinceMs - 800 && f.TMs <= sinceMs - 100 && f.Mouth.Length > 0).Select(f => f.Mouth).ToList();
        if (before.Count < 5) return true;
        return Enumerable.Range(0, Mouth.Length).Sum(i => (double)before.Max(m => m[i]) - before.Min(m => m[i])) >= config.MouthMoves;
    }

    /// <summary>The angle between two directions, each as <see cref="HeadPose"/> gives them, in degrees.</summary>
    public static double Between(double yaw1, double pitch1, double yaw2, double pitch2)
    {
        const double deg = Math.PI / 180;
        var (y1, p1, y2, p2) = (yaw1 * deg, pitch1 * deg, yaw2 * deg, pitch2 * deg);
        var same = Math.Sin(p1) * Math.Sin(p2) + Math.Cos(p1) * Math.Cos(p2) * Math.Cos(y1 - y2);
        return Math.Acos(Math.Clamp(same, -1, 1)) / deg;
    }
}
