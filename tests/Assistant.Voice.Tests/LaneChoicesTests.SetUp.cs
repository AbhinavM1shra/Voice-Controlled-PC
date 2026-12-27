using System.Text.Json;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Fixes 1, step 1 (24 Dec 2026): gestures while they are measured, and while they are switched on and off; and what the log says about it.</summary>
public sealed partial class LaneChoicesTests
{
    private string LogFile => Path.Combine(_folder, "vision.jsonl");

    /// <summary>The lines about the camera and the choices: why each was written, and what "now" says.</summary>
    private List<(string Why, JsonElement Now)> Changes() =>
        [.. Lines("vision.session").Select(l => (l.GetProperty("why").GetString() ?? l.GetProperty("event").GetString()!, l.GetProperty("settings").GetProperty("now")))];

    private List<JsonElement> Lines(string type)
    {
        using var file = new StreamReader(new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return [.. file.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).Where(l => l.GetProperty("type").GetString() == type)];
    }

    /// <summary>The face gestures are being measured, and the user turns them off: the hands must not wait for that for ever.</summary>
    [Fact]
    public void Turning_the_face_off_while_it_is_measured_does_not_block_the_hands()
    {
        var lane = Start(Only("smile", "thumbs_up"), LogFile);
        lane.SetUp();
        for (var end = _clock.NowMs + 1000; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), null);
        lane.Use(Only("smile", "thumbs_up") with { Face = false });
        Show(lane, All["thumbs_up"].Face, All["thumbs_up"].Hand);
        Assert.Contains(_done, i => All["thumbs_up"].Does(i));
        Assert.Contains(Changes(), c => c.Why == "gesture calibration stopped: the face gestures were turned off");
        // And they work when they are on again.
        lane.Use(Only("smile", "thumbs_up"));
        _done.Clear();
        Show(lane, All["smile"].Face, All["smile"].Hand);
        Assert.Contains(_done, i => All["smile"].Does(i));
    }

    /// <summary>The order of that morning: measured with a head that hardly moves, then the face gestures, and then gestures of all kinds.</summary>
    [Fact]
    public void After_a_measuring_that_did_not_work_gestures_go_on()
    {
        var lane = Start(new LaneChoices { On = GestureNames.AtFirst.Split(' ').ToHashSet() }, LogFile);
        lane.Command(VisionCommand.PointerOff, "test"); // the real pointer stays where it is
        lane.SetUp();
        for (var end = _clock.NowMs + 9500; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), null);
        for (var start = _clock.NowMs; _clock.NowMs < start + 13_000; _clock.NowMs += 33)
        {
            var makes = (_clock.NowMs - start) % 3000 >= 1200;
            Feed(lane, makes ? Look(0, "browInnerUp", "browOuterUpLeft", "browOuterUpRight", "mouthSmileLeft", "mouthSmileRight") : Look(0), null);
        }
        Assert.Contains(Changes(), c => c.Why.StartsWith("calibration failed: ", StringComparison.Ordinal));
        Assert.Contains(Changes(), c => c.Why == "gestures calibrated");
        foreach (var name in (string[])["thumbs_up", "one_finger", "smile", "three_fingers"])
        {
            _done.Clear();
            Show(lane, All[name].Face, All[name].Hand);
            Assert.Contains(_done, i => All[name].Does(i));
        }
    }

    /// <summary>One long stream of gestures, and all the while the user switches gestures on and off, also in the middle of one.</summary>
    [Fact]
    public void Gestures_can_be_switched_while_a_stream_of_them_plays()
    {
        string[] names = [.. All.Keys];
        var lane = Start(Only(names), LogFile);
        var wrong = new List<string>();
        for (var i = 0; i < names.Length; i++)
        {
            var (name, other) = (names[i], names[(i + 5) % names.Length]);
            // It is switched off a moment after it has begun, and on again in the middle of it. Another one is switched, too.
            var start = _clock.NowMs;
            _done.Clear();
            for (var step = 0; _clock.NowMs < start + 9000; _clock.NowMs += 33)
            {
                var into = _clock.NowMs - start;
                if (step == 0 && into > 150) (step, _) = (1, Switch(names.Where(n => n != name)));
                if (step == 1 && into > 2000)
                {
                    if (_done.Any(All[name].Does)) wrong.Add($"{name} is off, and was done");
                    (step, _) = (2, Switch(names.Where(n => n != other)));
                }
                // The gesture once more from its beginning, now that it is on.
                var at = into > 2500 ? into - 2500 : into;
                Feed(lane, into is > 2000 and <= 2500 ? Look(0) : All[name].Face(at), into is > 2000 and <= 2500 ? null : All[name].Hand(at));
            }
            if (!_done.Any(All[name].Does)) wrong.Add($"{name} is on again, and was not done");
            Switch(names);
            for (var end = _clock.NowMs + 2500; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), null);
        }
        Assert.Equal([], wrong);

        bool Switch(IEnumerable<string> on)
        {
            lane.Use(Only([.. on]));
            return true;
        }
    }

    /// <summary>What nobody could tell afterwards: which gestures were on, whether it was paused, hands-free, in practice, or measuring.</summary>
    [Fact]
    public void The_log_says_what_was_on_and_what_the_rest_did()
    {
        var lane = Start(Only("smile"), LogFile);
        var around = new LaneSurroundings(Paused: false, HandsFree: true, Practice: false);
        lane.Around = () => around;
        lane.Use(Only("smile", "one_finger"));
        lane.Use(Only("one_finger", "smile")); // the same: no line
        around = around with { Paused = true };
        lane.AroundChanged("paused");
        lane.SetUp();
        lane.Command(VisionCommand.GesturesOff, "test");
        var changes = Changes();
        Assert.Equal(["start", "the user's choices", "paused", "test"], changes.Select(c => c.Why));
        var (_, last) = changes[^1];
        Assert.Equal("""["one_finger","smile"]""", last.GetProperty("gestures").GetRawText());
        Assert.Equal((true, true, true, false), (last.GetProperty("paused").GetBoolean(), last.GetProperty("hands_free").GetBoolean(), last.GetProperty("measuring").GetBoolean(), last.GetProperty("practice").GetBoolean()));
    }

    /// <summary>Step 5: after Quit the camera is off, whoever shows that knows it, and the log has its last line.</summary>
    [Fact]
    public async Task At_the_end_the_camera_is_off_and_the_log_says_so()
    {
        var lane = Start(Only("thumbs_up"), LogFile);
        var looks = new List<bool>();
        lane.LookChanged += look => { lock (looks) looks.Add(look.CameraOn); };
        lane.Engine!.SetCamera(true);
        Assert.True(lane.Look.CameraOn);
        await lane.DisposeAsync();
        Assert.False(lane.Look.CameraOn);
        lock (looks) Assert.Equal([true, false], looks);
        Assert.Equal("end", Lines("vision.session")[^1].GetProperty("event").GetString());
        // Nothing holds the file any more.
        File.Move(LogFile, LogFile + ".moved");
    }

    /// <summary>The engine is stuck. Until now that left no trace: a gesture was only logged when it had been done.</summary>
    [Fact]
    public async Task A_gesture_that_the_engine_never_answers_is_in_the_log_and_the_next_one_goes_on()
    {
        var asked = 0;
        var lane = Start(Only("one_finger", "thumbs_up"), LogFile, TimeSpan.FromMilliseconds(50));
        lane.Publish = (_, _) =>
        {
            asked++;
            return new TaskCompletionSource<ActionResult?>().Task;
        };
        Show(lane, All["thumbs_up"].Face, All["thumbs_up"].Hand);
        for (var i = 0; i < 200 && Lines("vision.gesture").Count == 0; i++) await Task.Delay(10);
        var line = Lines("vision.gesture")[0];
        Assert.Equal(("thumbs_up", "fired", JsonValueKind.Null), (line.GetProperty("gesture").GetString(), line.GetProperty("outcome").GetString(), line.GetProperty("intent_id").ValueKind));
        Assert.Single(Changes(), c => c.Why == "the engine does not answer to a gesture");
        var before = asked;
        await Task.Delay(100);
        Show(lane, All["thumbs_up"].Face, All["thumbs_up"].Hand);
        Assert.True(asked > before);
    }
}
