using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Set-up on the program's own pages (24 Dec 2026): what the lane measures then, and that nothing else happens meanwhile.</summary>
public sealed partial class LaneChoicesTests
{
    private readonly List<MeasureNow> _told = [];
    private readonly List<string> _made = [];

    private VisionLane Guided(params string[] on)
    {
        var lane = Start(Only(on), LogFile);
        lane.Measured += _told.Add;
        lane.GestureMade += _made.Add;
        lane.Guided = true;
        return lane;
    }

    /// <summary>A head that turns to each dot as it comes: the middle, and then the corners from the top left, clockwise.</summary>
    private void Follow(VisionLane lane, double degrees, int ms = 12_000)
    {
        for (var end = _clock.NowMs + ms; _clock.NowMs < end && _told.LastOrDefault() is not { IsDone: true }; _clock.NowMs += 33)
        {
            var (across, up) = (_told.LastOrDefault()?.Point ?? 1) switch { 2 => (-1, 1), 3 => (1, 1), 4 => (1, -1), 5 => (-1, -1), _ => (0, 0) };
            Feed(lane, Turned(-across * degrees, up * degrees), null);
        }
    }

    private static FaceObservation Turned(double yaw, double pitch) => Look(0) with { Pose = new HeadPose((float)yaw, (float)pitch, 0) };

    [Fact]
    public void The_five_dots_are_told_one_after_the_other_and_the_head_is_measured()
    {
        var lane = Guided("smile");
        lane.Measure(Measuring.Head);
        Follow(lane, 15);
        Assert.Equal([1, 2, 3, 4, 5], _told.Select(m => m.Point).Distinct());
        Assert.True(_told[^1] is { What: Measuring.Head, IsDone: true, Problem: MeasureProblem.None });
        Assert.Contains(_told, m => m.Progress is > 0.3 and < 0.9);
        Assert.Contains(Changes(), c => c.Why.StartsWith("calibrated: ", StringComparison.Ordinal));
        // The face is not measured after it, as "calibrate" would.
        Assert.DoesNotContain(Changes(), c => c.Why.Contains("gesture calibration", StringComparison.Ordinal));
        for (var i = 0; i < 100; i++, _clock.NowMs += 33) Feed(lane, Look(0), null);
        Assert.True(_told[^1].IsDone);
    }

    [Fact]
    public void Too_little_and_nobody_there_are_told_apart()
    {
        var lane = Guided("smile");
        lane.Measure(Measuring.Head);
        Follow(lane, 0.5);
        Assert.Equal(MeasureProblem.TooSmall, _told[^1].Problem);
        _told.Clear();
        lane.Measure(Measuring.Head);
        for (var end = _clock.NowMs + 6000; _clock.NowMs < end && _told.LastOrDefault() is not { IsDone: true }; _clock.NowMs += 33) Feed(lane, null, null);
        Assert.Equal(MeasureProblem.NoFace, _told[^1].Problem);
        // One that is off, or that nobody knows, is said at once.
        _told.Clear();
        lane.Measure(Measuring.Face, "raise_eyebrows");
        Assert.Equal(MeasureProblem.NotThere, Assert.Single(_told).Problem);
    }

    /// <summary>"Calibrate", and then nobody was in front of the camera: it went on measuring for ever, and every gesture after it was ignored.</summary>
    [Fact]
    public void Gestures_go_on_when_nobody_was_there_while_the_head_was_measured()
    {
        var lane = Start(new LaneChoices { On = GestureNames.AtFirst.Split(' ').ToHashSet() }, LogFile);
        lane.Command(VisionCommand.PointerOff, "test"); // the real pointer stays where it is
        lane.SetUp();
        for (var end = _clock.NowMs + 6000; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, null, null);
        Assert.Contains(Changes(), c => c.Why.StartsWith("calibration failed: ", StringComparison.Ordinal));
        Show(lane, All["thumbs_up"].Face, All["thumbs_up"].Hand);
        Assert.Contains(_done, i => All["thumbs_up"].Does(i));
    }

    /// <summary>Only the one that was asked for, twice, and its range counts afterwards.</summary>
    [Fact]
    public void One_gesture_is_measured_and_the_others_keep_theirs()
    {
        var lane = Guided("smile", "raise_eyebrows");
        lane.Measure(Measuring.Face, "smile");
        for (var end = _clock.NowMs + 15_000; _clock.NowMs < end && _told.LastOrDefault() is not { IsDone: true }; _clock.NowMs += 33)
            Feed(lane, _told.LastOrDefault() is { Rests: false } ? Look(0, "mouthSmileLeft", "mouthSmileRight") : Look(0), null);
        Assert.True(_told[^1] is { What: Measuring.Face, IsDone: true, Problem: MeasureProblem.None });
        Assert.Contains(_told, m => m is { Rests: false, Times: 0, Level: > 0.8 });
        Assert.Contains(_told, m => m is { Rests: false, Times: 1 });
        Assert.Equal(["smile"], lane.Faces!.Ranges!.Keys);
        // Hardly moved: it is said, and nobody has to guess why the gesture doesn't work.
        _told.Clear();
        lane.Measure(Measuring.Face, "raise_eyebrows");
        for (var end = _clock.NowMs + 15_000; _clock.NowMs < end && _told.LastOrDefault() is not { IsDone: true }; _clock.NowMs += 33) Feed(lane, Look(0), null);
        Assert.Equal(MeasureProblem.TooSmall, _told[^1].Problem);
    }

    /// <summary>While the pages are open a gesture is told and does nothing: a smile must not open the microphone, and a thumb not change the volume.</summary>
    [Fact]
    public void Gestures_are_only_told_until_set_up_is_closed()
    {
        var lane = Guided("one_finger", "thumbs_up", "smile");
        Show(lane, NoFace, NoHand); // the camera has been on for a while
        Show(lane, All["one_finger"].Face, All["one_finger"].Hand);
        Show(lane, All["smile"].Face, All["smile"].Hand);
        Assert.Contains(_made, m => m is "scroll_up" or "scroll_down");
        Assert.Contains("listen", _made);
        Assert.Empty(_done);
        lane.Guided = false;
        _made.Clear();
        Show(lane, All["one_finger"].Face, All["one_finger"].Hand);
        Assert.Contains(_done, i => All["one_finger"].Does(i));
        Assert.Empty(_made);
    }

    [Fact]
    public void Closing_ends_the_measuring()
    {
        var lane = Guided("smile", "thumbs_up");
        lane.Measure(Measuring.Head);
        for (var i = 0; i < 40; i++, _clock.NowMs += 33) Feed(lane, Look(0), null);
        Assert.NotEmpty(_told);
        lane.Guided = false;
        _told.Clear();
        // The hands wait while something is measured, so they show that nothing is.
        Show(lane, All["thumbs_up"].Face, All["thumbs_up"].Hand);
        Assert.Contains(_done, i => All["thumbs_up"].Does(i));
        Assert.Empty(_told);
        lane.Measure(Measuring.Head); // not without the pages
        for (var i = 0; i < 40; i++, _clock.NowMs += 33) Feed(lane, Look(0), null);
        Assert.Empty(_told);
    }

    /// <summary>The camera goes off in the middle: the page must not wait for ever.</summary>
    [Fact]
    public async Task A_camera_that_goes_off_ends_it_too()
    {
        var lane = Guided("smile");
        lane.Measure(Measuring.Head);
        for (var i = 0; i < 40; i++, _clock.NowMs += 33) Feed(lane, Look(0), null);
        lane.Command(VisionCommand.CameraOff, "test");
        for (var i = 0; i < 600 && _told.LastOrDefault() is not { IsDone: true }; i++) await Task.Delay(10);
        Assert.Equal(MeasureProblem.NotThere, _told[^1].Problem);
    }
}
