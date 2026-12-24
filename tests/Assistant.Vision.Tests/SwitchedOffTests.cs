using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Fixes 1, step 4: what counts as showing a gesture that is switched off.</summary>
public class SwitchedOffTests
{
    private static readonly GestureConfig Config = GestureConfig.Load();
    private static readonly LaneChoices Off = new() { On = new HashSet<string> { Gestures.Smile } };

    private static FaceObservation Eyes(double score)
    {
        var blendshapes = new float[FaceModel.BlendshapeNames.Length];
        blendshapes[Array.IndexOf(FaceModel.BlendshapeNames, "eyeBlinkLeft")] = (float)score;
        blendshapes[Array.IndexOf(FaceModel.BlendshapeNames, "eyeBlinkRight")] = (float)score;
        return new FaceObservation(0.95f, new float[FaceModel.Landmarks * 3], blendshapes, new HeadPose(0, 0, 0) { Turned = 5 }, new RotatedRect(0, 0, 1, 1, 0), 1, false);
    }

    private static int Blinks(double closed, params (int At, int Ms)[] blinks)
    {
        var off = new SwitchedOff(Config.Face.DoubleBlink, Config.Face);
        var told = 0;
        for (long t = 0; t < 6000; t += 33)
            if (off.Face(Eyes(blinks.Any(b => t >= b.At && t < b.At + b.Ms) ? closed : 0.08), null, Off, t) is not null) told++;
        return told;
    }

    [Fact]
    public void Only_a_clear_double_blink_counts_because_people_blink()
    {
        Assert.Equal(1, Blinks(0.8, (2000, 150), (2350, 150)));
        Assert.Equal(1, Blinks(0.8, (2000, 150), (2350, 150), (4000, 150), (4350, 150))); // once
        Assert.Equal(0, Blinks(0.8, (2000, 150)));
        Assert.Equal(0, Blinks(0.5, (2000, 150), (2350, 150))); // enough for a click when it is on, but not clear
        Assert.Equal(0, Blinks(0.8, (2000, 150), (2700, 150))); // slowly
    }

    [Fact]
    public void A_double_blink_that_is_on_is_not_told()
    {
        var off = new SwitchedOff(Config.Face.DoubleBlink, Config.Face);
        Assert.Equal("two_fingers", off.Made(Gestures.TwoFingers, Off));
        Assert.Null(off.Made(Gestures.TwoFingers, Off));
        Assert.Null(off.Made(Gestures.BlinkTwice, new LaneChoices()));
        Assert.Null(off.Made(Gestures.Smile, Off));
        for (long t = 0; t < 4000; t += 33) Assert.Null(off.Face(Eyes(t is > 2000 and < 2150 or > 2350 and < 2500 ? 0.8 : 0.08), null, new LaneChoices(), t));
    }
}
