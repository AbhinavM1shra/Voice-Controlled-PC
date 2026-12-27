using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>27 Dec 2026: raised eyebrows that never clicked. The numbers of the first test are from a recording of 18 December (angles only).</summary>
public class FaceAttentionTests
{
    private static readonly GestureConfig Config = GestureConfig.Default;

    private static FaceObservation Face(double yaw, double pitch, double brows = 0, double jaw = 0)
    {
        var scores = new float[FaceModel.BlendshapeNames.Length];
        foreach (var name in (string[])["browInnerUp", "browOuterUpLeft", "browOuterUpRight"]) scores[Array.IndexOf(FaceModel.BlendshapeNames, name)] = (float)brows;
        foreach (var name in (string[])["jawOpen", "mouthFunnel", "mouthLowerDownLeft"]) scores[Array.IndexOf(FaceModel.BlendshapeNames, name)] = (float)jaw;
        var turned = FaceAttention.Between(yaw, pitch, 0, 0);
        return new FaceObservation(0.99f, [], scores, new HeadPose((float)yaw, (float)pitch, 0) { Turned = (float)turned }, new RotatedRect(0, 0, 1, 1, 0), 1, false);
    }

    /// <summary>What becomes of raised eyebrows that begin at 2000 ms, while the face goes this way.</summary>
    private static GestureSuppressed? Raise(Func<long, (double Yaw, double Pitch)> head, (double, double)? rest = null, bool voices = false, Func<long, double>? jaw = null)
    {
        var defs = FaceGestureSet.Load(Config.Face, Path.Combine(AppContext.BaseDirectory, "data", "gestures.yaml"));
        var faces = new FaceGestures([.. defs.Where(d => d.Id == "raise_eyebrows")], Config.Face, Config.Calibration);
        var attention = new FaceAttention(Config.Face);
        for (var t = 0L; t < 3000; t += 33)
        {
            var (yaw, pitch) = head(t);
            var face = Face(yaw, pitch, t >= 2000 ? 0.7 : 0.04, jaw?.Invoke(t) ?? 0);
            attention.Add(face, rest, t);
            if (faces.Update(face, began => FaceGestures.WhyNot(face, Config.Face, true, voices && attention.Spoke(began), away: attention.Away(began)), t) is [var made]) return made.Reason;
        }
        throw new InvalidOperationException("The eyebrows were not seen.");
    }

    private static double Ramp(long t, long from, long to, double a, double b) => a + (b - a) * Math.Clamp((t - from) / (double)(to - from), 0, 1);

    [Fact]
    public void Who_leans_back_with_raised_eyebrows_still_looks_at_the_screen()
    {
        Assert.Null(Raise(_ => (0, 7)));
        Assert.Null(Raise(t => (-3, Ramp(t, 1800, 2400, 7, 41))));
        // From much further away the face can't be read.
        Assert.Equal(GestureSuppressed.FaceTurnedAway, Raise(t => (0, Ramp(t, 1800, 2400, 7, 50))));
    }

    [Fact]
    public void Who_was_turned_away_did_not_mean_the_PC()
    {
        Assert.Equal(GestureSuppressed.FaceTurnedAway, Raise(_ => (40, 0)));
        // Back to the camera from the side: that looked like raised eyebrows in a recording, and clicked.
        Assert.Equal(GestureSuppressed.FaceTurnedAway, Raise(t => (Ramp(t, 1700, 2200, 71, 12), 5)));
    }

    [Fact]
    public void With_the_camera_to_the_side_it_counts_from_where_the_user_looks()
    {
        Assert.Null(Raise(_ => (38, 5), rest: (36, 4)));
        Assert.Equal(GestureSuppressed.FaceTurnedAway, Raise(_ => (-10, 60), rest: (36, 4)));
        Assert.Equal(GestureSuppressed.FaceTurnedAway, Raise(_ => (62, 0), rest: (50, 0)));
    }

    /// <summary>In hands-free every voice in the room is heard. The camera sees whose it is.</summary>
    [Fact]
    public void Other_peoples_voices_do_not_hold_it_back()
    {
        Assert.Null(Raise(_ => (0, 5), voices: true));
        Assert.Equal(GestureSuppressed.Speaking, Raise(_ => (0, 5), voices: true, jaw: t => 0.1 + 0.1 * Math.Sin(t / 60.0)));
    }

    [Fact]
    public void Without_a_mouth_to_see_any_voice_counts()
    {
        var attention = new FaceAttention(Config.Face);
        for (var t = 0L; t < 1000; t += 33) attention.Add(Face(0, 0) with { Blendshapes = [] }, null, t);
        Assert.True(attention.Spoke(1000));
        Assert.True(new FaceAttention(Config.Face).Spoke(0));
        Assert.True(new FaceAttention(Config.Face).Away(0));
    }

    [Fact]
    public void The_angle_between_two_directions()
    {
        Assert.Equal(0, FaceAttention.Between(20, 10, 20, 10), 3);
        Assert.Equal(30, FaceAttention.Between(20, 0, -10, 0), 3);
        Assert.Equal(25, FaceAttention.Between(5, 15, 5, -10), 3);
        Assert.Equal(60, FaceAttention.Between(45, 45, 0, 0), 3);
    }
}
