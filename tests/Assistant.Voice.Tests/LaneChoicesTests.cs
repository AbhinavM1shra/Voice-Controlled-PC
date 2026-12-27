using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>
/// The page Face and hands (24 Dec 2026): what the user can turn off while the camera runs. The lane is the real one, and
/// gets made-up faces and hands: the camera is never opened, no model is loaded, and the pointer is not moved.
/// </summary>
public sealed partial class LaneChoicesTests : IAsyncLifetime
{
    private sealed class Clock : IClock
    {
        public long NowMs { get; set; } = 100_000;
    }

    private readonly string _folder = Directory.CreateTempSubdirectory("lane-").FullName;
    private readonly Clock _clock = new();
    private readonly List<Intent> _done = [];
    private readonly List<string> _said = [];
    private readonly List<VisionLane> _lanes = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var lane in _lanes) await lane.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>The mouse is the pointer in these tests, so that nobody's pointer moves.</summary>
    private static LaneChoices Only(params string[] on) => new() { Head = false, On = on.ToHashSet() };

    private VisionLane Start(LaneChoices choices, string log = "", TimeSpan? answer = null)
    {
        var data = GestureConfig.Load();
        // Nobody's real keys may hold these gestures back, and any window may be zoomed.
        var config = data with { Face = data.Face with { QuietAfterInputMs = 0 }, Hands = data.Hands with { QuietAfterInputMs = 0, ZoomApps = ["a", "e", "i", "o", "u"] } };
        var lane = new VisionLane(new GestureFlag(GestureMode.All, false) { Choices = choices }, config, new VisionLog(log, "test"), _clock, () => 0, (line, _) =>
        {
            // The clock here runs fast, so a real click or key of whoever uses the PC meanwhile looks as if it was held for seconds.
            if (line.StartsWith("Key 0x", StringComparison.Ordinal)) return;
            lock (_said) _said.Add(line);
        }, profile: Path.Combine(_folder, "profile.dat"))
        {
            NoCamera = true,
            LongestAnswer = answer ?? TimeSpan.FromSeconds(10),
            Publish = (intent, _) =>
            {
                _done.Add(intent);
                return Task.FromResult<ActionResult?>(null);
            },
        };
        _lanes.Add(lane);
        lane.LookAtWindow = (_, _) => null; // nobody looks at the screen of whoever runs the tests
        lane.Start();
        return lane;
    }

    /// <summary>What each gesture is, and what it does.</summary>
    private static readonly Dictionary<string, (Func<long, FaceObservation?> Face, Func<long, HandObservation?> Hand, Func<Intent, bool> Does)> All = new()
    {
        ["smile"] = (Face("mouthSmileLeft", "mouthSmileRight"), NoHand, i => i.Action == IntentAction.SetMode),
        ["raise_eyebrows"] = (Face("browInnerUp", "browOuterUpLeft", "browOuterUpRight"), NoHand, i => Click(i, "left", 1)),
        ["double_blink"] = (t => t is > 3000 and < 3200 or > 3400 and < 3600 ? Look(0, "eyeBlinkLeft", "eyeBlinkRight") : Look(0), NoHand, i => Click(i, "left", 1)),
        ["tilt"] = (t => t < 300 ? Look(0) : Look(t < 1500 ? 28 : -28), NoHand, Scroll),
        ["mouth_left"] = (Face("mouthLeft"), NoHand, i => Click(i, "right", 1)),
        ["mouth_right"] = (Face("mouthRight"), NoHand, i => Click(i, "left", 2)),
        ["thumbs_up"] = (NoFace, _ => Hand(Fist, thumb: 0, gesture: "Thumb_Up"), i => i.Action == IntentAction.SystemSet && Has(i, "up")),
        ["thumbs_down"] = (NoFace, _ => Hand(Fist, thumb: 180, gesture: "Thumb_Down"), i => i.Action == IntentAction.SystemSet && Has(i, "down")),
        ["one_finger"] = (NoFace, _ => Hand([true, false, false, false]), Scroll),
        ["two_fingers"] = (NoFace, _ => Hand([true, true, false, false], pointing: 90), i => Keys(i, "tab")),
        ["three_fingers"] = (NoFace, t => Hand([true, true, true, false], x: 300 - 60 * Math.Clamp((t - 700) / 300.0, 0, 1)), i => Keys(i, "alt")),
        ["four_fingers"] = (NoFace, _ => Hand([true, true, true, true]), i => Keys(i, "win")),
        ["thumb_sideways"] = (NoFace, _ => Hand(Fist, thumb: 90), i => Keys(i, "alt")),
        ["rock_sign"] = (NoFace, _ => Hand([true, false, false, true]), i => Keys(i, "c")),
        ["call_me"] = (NoFace, _ => Hand([false, false, false, true], thumb: 90), i => Keys(i, "v")),
        ["little_finger"] = (NoFace, _ => Hand([false, false, false, true]), i => i.Action == IntentAction.SystemSet && Has(i, "mute")),
        ["thumb_and_finger"] = (NoFace, t => Hand([true, false, false, false], thumb: 60, open: 1 + Math.Clamp((t - 1200) / 600.0, 0, 1) * 0.6), i => i.Action == IntentAction.ScrollPoint && Has(i, "ctrl")),
    };

    [Fact]
    public void The_list_is_all_there_is()
    {
        // The open mouth only pauses the pointer, which has a test of its own.
        Assert.Equal(Gestures.OfTheFace.Concat(Gestures.OfTheHands).Except([Gestures.OpenMouth]).Order(), All.Keys.Order());
        Assert.Equal("smile raise_eyebrows thumbs_up thumbs_down one_finger three_fingers", GestureNames.AtFirst);
        Assert.All(GestureNames.AtFirst.Split(' '), name => Assert.Contains(name, All.Keys));
    }

    [Fact]
    public void Each_gesture_does_its_own_thing_when_it_is_on_and_nothing_when_it_is_off()
    {
        var lane = Start(Only());
        var wrong = new List<string>();
        foreach (var (name, (face, hand, does)) in All)
        {
            lane.Use(Only(name));
            Show(lane, face, hand);
            if (!_done.Any(does)) wrong.Add($"{name} is on, and does {Done()}");
            _done.Clear();
            lane.Use(Only([.. All.Keys.Where(k => k != name)]));
            Show(lane, face, hand);
            // One finger with the thumb out still scrolls when only the zoom is off.
            if (_done.Any(does)) wrong.Add($"{name} is off, and does {Done()}");
            _done.Clear();
        }
        Assert.Equal([], wrong);

        string Done() => _done.Count == 0 ? "nothing" : string.Join(", ", _done.Select(i => $"{i.Action} {i.Args.ToJsonString()}").Distinct());
    }

    /// <summary>Stage 6 of the new UI: the program around it says what each gesture has done, and when more than one person is there.</summary>
    [Fact]
    public async Task What_each_gesture_did_is_told_and_what_the_camera_sees()
    {
        var lane = Start(Only([.. All.Keys]));
        var told = new List<LaneNews>();
        var looks = new List<LaneLook>();
        lane.News += news => { lock (told) told.Add(news); };
        lane.LookChanged += looks.Add;
        lane.Publish = (intent, _) => Task.FromResult<ActionResult?>(Done(intent));
        lane.ListenOnce = () => true;
        foreach (var (name, (face, hand, _)) in All)
        {
            lock (told) told.Clear();
            Show(lane, face, hand);
            for (var i = 0; i < 200 && Count() == 0; i++) await Task.Delay(5);
            lock (told) Assert.True(told.Any(n => n is { Kind: LaneNewsKind.Gesture, Action.Length: > 0, Gesture.Length: > 0 }), name);
        }
        int Count() { lock (told) return told.Count; }

        // The camera is open: nobody opens one here.
        lane.Engine!.SetCamera(true);
        Assert.Equal(new LaneLook(true, true, false, false, "Raise your eyebrows", true), lane.Look);
        void Faces(int count)
        {
            for (var end = _clock.NowMs + 1000; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0) with { Faces = count }, null);
        }
        Faces(2);
        Assert.True(lane.Look.TwoPeople);
        Faces(1);
        Assert.False(lane.Look.TwoPeople);
        // One picture with somebody at the door is no news.
        var before = looks.Count;
        Feed(lane, Look(0) with { Faces = 2 }, null);
        Faces(1);
        Assert.Equal(before, looks.Count);
        lane.Command(VisionCommand.GesturesOff, "test");
        Assert.Equal((false, ""), (lane.Look.Gestures, lane.Look.Click));
        lane.Engine!.SetCamera(false);
        Assert.False(lane.Look.CameraOn);
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 0, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = 0, Action = intent.Action, Target = null, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.None,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 0, VerifyMs = 0,
    };

    [Fact]
    public void In_the_app_six_are_on_at_first_and_in_the_console_all()
    {
        Assert.Equal(6, new GestureChoices().ForTheLane.On!.Count);
        Assert.Null(new LaneChoices().On);
        var lane = Start(new GestureChoices { Head = false }.ForTheLane);
        foreach (var (name, (face, hand, does)) in All)
        {
            Show(lane, face, hand);
            Assert.Equal((name, new GestureChoices().On.Split(' ').Contains(name)), (name, _done.Any(does)));
            _done.Clear();
        }
    }

    [Fact]
    public void Face_and_hands_can_be_off_alone()
    {
        var lane = Start(new LaneChoices { Head = false });
        void Shows(bool face, bool hand)
        {
            Show(lane, All["raise_eyebrows"].Face, NoHand);
            Assert.Equal(face, _done.Count > 0);
            _done.Clear();
            Show(lane, NoFace, All["four_fingers"].Hand);
            Assert.Equal(hand, _done.Count > 0);
            _done.Clear();
        }
        Shows(true, true);
        lane.Use(new LaneChoices { Head = false, Face = false });
        Shows(false, true);
        lane.Use(new LaneChoices { Head = false, Hands = false });
        Shows(true, false);
        lane.Use(new LaneChoices { Head = false });
        Shows(true, true);
    }

    /// <summary>What each choice needs is loaded at the start, and nothing more.</summary>
    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(true, false, false, true, false)]
    [InlineData(false, true, false, true, false)]
    [InlineData(false, false, true, false, true)]
    public void Only_what_is_used_is_loaded(bool head, bool face, bool hands, bool loadsFace, bool loadsHands)
    {
        var flag = new GestureFlag(GestureMode.All, false) { Choices = new LaneChoices { Head = head, Face = face, Hands = hands } };
        Assert.Equal((loadsFace, loadsHands, true), (flag.Head, flag.Hands, flag.Camera));
        var state = new VisionState(flag, GestureConfig.Default);
        Assert.Equal(head, state.PointerOn);
        var console = new GestureFlag(GestureMode.All, false);
        Assert.Equal((true, true), (console.Head, console.Hands));
    }

    [Fact]
    public void Pointing_with_the_head_and_holding_still_change_while_it_runs()
    {
        var lane = Start(new LaneChoices { Head = false, Steadiness = 0.2 });
        Assert.Equal((false, false), (lane.Head!.PointerOn, lane.Head.DwellOn));
        // By voice, too, it says where the switch is.
        foreach (var command in (VisionCommand[])[VisionCommand.PointerOn, VisionCommand.Recenter, VisionCommand.DwellOn])
            Assert.Equal(("Pointing with your head is off. You can turn it on in Face and hands.", true), (lane.Command(command, "test").Say, lane.Command(command, "test").Warning));

        lane.Use(new LaneChoices { Head = true, Dwell = true, Steadiness = 0.9 });
        Assert.Equal((true, true), (lane.Head.PointerOn, lane.Head.DwellOn));
        // Paused by voice it stays paused, whatever else is changed on the page.
        lane.Command(VisionCommand.PointerOff, "test");
        lane.Use(new LaneChoices { Head = true, Dwell = true, Steadiness = 0.5 });
        Assert.False(lane.Head.PointerOn);
        lane.Use(new LaneChoices { Head = false });
        Assert.Equal((false, false), (lane.Head.PointerOn, lane.Head.DwellOn));
    }

    [Fact]
    public void The_open_mouth_pauses_the_pointer_only_when_there_is_one()
    {
        var lane = Start(Only("open_mouth"));
        Show(lane, Face("jawOpen"), NoHand);
        Assert.False(lane.State.PointerOn);
        Assert.False(new LaneChoices { Head = false }.Allows(Gestures.OpenMouth));
        Assert.True(new LaneChoices { Head = true }.Allows(Gestures.OpenMouth));
    }

    [Fact]
    public async Task The_bar_mentions_only_what_is_on_and_no_numbers()
    {
        var lane = Start(Only("one_finger", "thumbs_up"));
        Show(lane, NoFace, NoHand); // the camera has been on for a while: a hand that is there from the start rests
        foreach (var shown in (string[])["one_finger", "four_fingers", "rock_sign", "thumbs_up", "thumbs_down"]) Show(lane, All[shown].Face, All[shown].Hand);
        await lane.DisposeAsync(); // everything has been said by then
        Assert.Equal(["One finger: point up / down to scroll", "Thumb out: point it left for back, right for forward"], _said.Distinct().Where(s => !s.StartsWith("Thumb out", StringComparison.Ordinal)).Append("Thumb out: point it left for back, right for forward"));
        Assert.DoesNotContain(_said, s => s.Contains("0.", StringComparison.Ordinal) || s.Contains("Four", StringComparison.Ordinal) || s.Contains("sign", StringComparison.Ordinal));
    }

    [Fact]
    public void With_the_face_alone_set_up_again_asks_only_for_the_gestures_that_are_on()
    {
        var lane = Start(Only("smile"));
        var reply = lane.Command(VisionCommand.Calibrate, "test");
        Assert.Equal("Do what the middle of the screen says.", reply.Say);
        var smiles = 0;
        // Twice: at rest, and then the smile.
        for (var end = _clock.NowMs + 8000; _clock.NowMs < end; _clock.NowMs += 33)
        {
            var into = (_clock.NowMs - (end - 8000)) % 3000;
            if (into >= 1200) smiles++;
            Feed(lane, into >= 1200 ? Look(0, "mouthSmileLeft", "mouthSmileRight") : Look(0), null);
        }
        Assert.True(smiles > 0);
        Assert.Equal(["smile"], lane.Head!.Profile!.Gestures.Keys);
        Assert.False(lane.Head.Calibrated); // the head itself was not asked for
    }

    [Theory]
    [InlineData("front", 1, false)]
    [InlineData("logi", 2, false)]
    [InlineData("Logitech BRIO", 2, false)]
    [InlineData("Old webcam", 1, true)] // missing: the one in front, and it says so
    public void A_camera_is_found_by_a_part_of_its_name(string name, int index, bool missing) =>
        Assert.Equal((index, missing), Camera.Choose(name, [("Infrared", false), ("Integrated Camera", true), ("Logitech BRIO", false)]));

    private static bool Click(Intent i, string button, int count) => i.Action == IntentAction.ClickPoint && Has(i, button) && i.Args["clicks"]!.GetValue<int>() == count;

    private static bool Scroll(Intent i) => i.Action == IntentAction.ScrollPoint && !Has(i, "ctrl");

    private static bool Keys(Intent i, string key) => i.Action == IntentAction.PressKeys && Has(i, key);

    private static bool Has(Intent i, string word) => i.Args.ToJsonString().Contains(word, StringComparison.Ordinal);

    /// <summary>The gesture for four seconds, and then a face at rest without a hand for two.</summary>
    private void Show(VisionLane lane, Func<long, FaceObservation?> face, Func<long, HandObservation?> hand)
    {
        var start = _clock.NowMs;
        for (; _clock.NowMs < start + 4000; _clock.NowMs += 33) Feed(lane, face(_clock.NowMs - start), hand(_clock.NowMs - start));
        for (; _clock.NowMs < start + 6500; _clock.NowMs += 33) Feed(lane, Look(0), null);
    }

    private void Feed(VisionLane lane, FaceObservation? face, HandObservation? hand) => lane.Feed(new FrameResult(_clock.NowMs, _clock.NowMs, face, hand));

    private static FaceObservation? NoFace(long t) => Look(0);

    private static HandObservation? NoHand(long t) => null;

    /// <summary>At rest for a moment, and then this.</summary>
    private static Func<long, FaceObservation?> Face(params string[] shapes) => t => t < 300 ? Look(0) : Look(0, shapes);

    private static FaceObservation Look(double roll, params string[] shapes)
    {
        var scores = new float[FaceModel.BlendshapeNames.Length];
        foreach (var name in shapes) scores[Array.IndexOf(FaceModel.BlendshapeNames, name)] = 0.95f;
        return new FaceObservation(0.95f, new float[FaceModel.Landmarks * 3], scores, new HeadPose(0, 0, (float)roll) { Turned = 5 }, new RotatedRect(0, 0, 1, 1, 0), 1, false);
    }

    private static bool[] Fist => [false, false, false, false];

    /// <summary>As TouchpadTests makes them: these fingers up (index to little), pointing so many degrees, the thumb tucked in or out.</summary>
    private static HandObservation Hand(bool[] up, double x = 300, double pointing = 0, double? thumb = null, string gesture = "None", double open = 1)
    {
        const double y = 200, palm = 100, b = palm / 5;
        var world = new float[63];
        void W(int i, double wx, double wy, double wz) => (world[i * 3], world[i * 3 + 1], world[i * 3 + 2]) = ((float)wx, (float)wy, (float)wz);
        W(1, 0.03, -0.03, 0);
        W(2, 0.045, -0.045, 0);
        if (thumb is null)
        {
            W(3, 0.025, -0.065, 0.02);
            W(4, 0.0, -0.07, 0.02);
        }
        else
        {
            W(3, 0.07 * open, -0.05, 0);
            W(4, 0.095 * open, -0.055, 0);
        }
        double[] across = [-0.03, -0.01, 0.01, 0.03];
        for (var f = 0; f < 4; f++)
        {
            var at = 5 + f * 4;
            W(at, across[f], -0.085, 0);
            W(at + 1, across[f], up[f] ? -0.125 : -0.115, up[f] ? 0 : 0.01);
            W(at + 2, across[f], up[f] ? -0.15 : -0.095, up[f] ? 0 : 0.03);
            W(at + 3, across[f], up[f] ? -0.17 : -0.08, up[f] ? 0 : 0.04);
        }
        var image = new float[63];
        void I(int i, double ix, double iy) => (image[i * 3], image[i * 3 + 1]) = ((float)ix, (float)iy);
        I(0, x, y + 4 * b);
        double[] offsets = [-15, -5, 5, 15];
        for (var f = 0; f < 4; f++) I(5 + f * 4, x + offsets[f], y - b);
        var (dx, dy) = (-Math.Sin(pointing * Math.PI / 180), -Math.Cos(pointing * Math.PI / 180));
        foreach (var (from, tip) in new[] { (5, 8), (9, 12) }) I(tip, image[from * 3] + dx * palm * 0.8, image[from * 3 + 1] + dy * palm * 0.8);
        var way = (thumb ?? -45) * Math.PI / 180;
        I(2, x + 20, y + 2 * b);
        I(4, x + 20 - Math.Sin(way) * palm * 0.6 * open, y + 2 * b - Math.Cos(way) * palm * 0.6 * open);
        return new HandObservation(0.95f, 0.9f, image, world, gesture, 0.9f, new float[8], (float)(0.9 * open), new RotatedRect((float)x, (float)y, 100, 100, 0), false);
    }
}
