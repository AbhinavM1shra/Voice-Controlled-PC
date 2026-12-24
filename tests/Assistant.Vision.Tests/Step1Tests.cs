using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Config;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 1: the flag, the gesture: settings, the voice command phrases and what each command does.</summary>
public class Step1Tests
{
    // ---- The flag -------------------------------------------------------------------------------

    [Theory]
    [InlineData("--gesture", GestureMode.All)]
    [InlineData("--gesture=face", GestureMode.Face)]
    [InlineData("--gesture=mouse", GestureMode.Mouse)]
    [InlineData("--gesture=all", GestureMode.All)]
    [InlineData("--gesture=MOUSE", GestureMode.Mouse)]
    public void Each_flag_value_sets_its_mode(string arg, GestureMode mode)
    {
        Assert.True(GestureFlag.TryApply(arg, GestureFlag.None, out var flag));
        Assert.Equal(mode, flag.Mode);
        Assert.False(flag.Record);
        Assert.True(flag.On);
    }

    [Fact]
    public void What_each_mode_runs()
    {
        Assert.False(new GestureFlag(GestureMode.Off, false).On);
        Assert.False(new GestureFlag(GestureMode.Mouse, false).Camera);
        Assert.True(new GestureFlag(GestureMode.Face, false).Camera);
        Assert.False(new GestureFlag(GestureMode.Face, false).Hands);
        Assert.True(new GestureFlag(GestureMode.All, false).Hands);
    }

    [Fact]
    public void Record_goes_with_any_mode_but_not_alone()
    {
        Assert.True(GestureFlag.TryApply("--gesture-record", GestureFlag.None, out var flag));
        Assert.Throws<ArgumentException>(flag.Check);
        Assert.True(GestureFlag.TryApply("--gesture=mouse", flag, out var both));
        both.Check();
        Assert.True(both.Record);
        Assert.Equal(GestureMode.Mouse, both.Mode);
    }

    [Theory]
    [InlineData("--gesture=eyes")]
    [InlineData("--gesture=")]
    public void Unknown_values_throw(string arg) => Assert.Throws<ArgumentException>(() => GestureFlag.TryApply(arg, GestureFlag.None, out _));

    [Fact]
    public void Two_different_modes_throw()
    {
        GestureFlag.TryApply("--gesture=face", GestureFlag.None, out var face);
        Assert.Throws<ArgumentException>(() => GestureFlag.TryApply("--gesture=all", face, out _));
        Assert.Throws<ArgumentException>(() => GestureFlag.TryApply("--gesture", face, out _));
        // 21 Dec 2026: plain --gesture is --gesture=all, so the two together are one mode.
        GestureFlag.TryApply("--gesture", GestureFlag.None, out var all);
        Assert.True(GestureFlag.TryApply("--gesture=all", all, out var both));
        Assert.Equal(GestureMode.All, both.Mode);
    }

    [Fact]
    public void Other_arguments_are_not_gesture_flags()
    {
        Assert.False(GestureFlag.TryApply("--gestures", GestureFlag.None, out _));
        Assert.False(GestureFlag.TryApply("--feedback", GestureFlag.None, out _));
    }

    // ---- The settings ---------------------------------------------------------------------------

    [Fact]
    public void Understand_yaml_has_the_briefs_starting_values()
    {
        var config = GestureConfig.Load();
        Assert.Equal("Ctrl+Alt+X", config.Hotkey); // the brief's Ctrl+Alt+G is Word's SelectAndScrollToNextE2o
        Assert.Equal(5, config.StatsEveryS);
        Assert.Equal(400, config.Deixis.BeforeWordMs);
        Assert.Equal(0.60, config.Deixis.MinShare);
        Assert.Equal(10, config.Deixis.HistoryS);
        Assert.Equal(60, config.Deixis.SampleHz);
        Assert.Equal(150, config.Deixis.ControlsDebounceMs);
        Assert.Equal((640, 480, 30), (config.Camera.Width, config.Camera.Height, config.Camera.Fps));
        Assert.Equal(15, config.Camera.MinSharedFps);
        Assert.Equal(5, config.Camera.IdleOffMinutes);
        Assert.Equal(["NPU", "GPU", "CPU"], config.Models.Devices);
        Assert.Equal(0.5, config.Models.FaceRedetectBelow);
        Assert.Equal((0.2, 0.2, 1.0), (config.Pointer.MinCutoffHz, config.Pointer.Beta, config.Pointer.DCutoffHz));
        Assert.Equal((1.0, 0.3), (config.Pointer.KalmanDriftDeg, config.Pointer.KalmanNoiseDeg));
        Assert.Equal(48, config.Pointer.SnapRadiusPx);
        Assert.Equal(0.25, config.Pointer.SnapSwitch);
        Assert.Equal(0.10, config.Pointer.Margin);
        Assert.Equal(60, config.Pointer.RateHz);
        Assert.False(config.Dwell.Enabled);
        Assert.Equal((15.0, 1000), (config.Dwell.StillPx, config.Dwell.HoldMs));
        Assert.Equal((0.6, 0.35, 800), (config.Face.Enter, config.Face.Exit, config.Face.RefractoryMs));
        Assert.Equal((0.7, 30.0, 300), (config.Face.MinPresence, config.Face.MaxTurnDeg, config.Face.QuietAfterSpeechMs));
        Assert.Equal(300, config.Face.ClickStillMs);
        Assert.Equal((0.85, 1.0), (config.Face.ConfidenceLow, config.Face.ConfidenceHigh));
        Assert.Equal((150, 600), (config.Hands.PinchClickMs, config.Hands.PinchDragMs));
        Assert.Equal((25.0, 15.0, 20.0), (config.Performance.TargetFps, config.Performance.SpeechFps, config.Performance.DecodeSlowdownMs));
    }

    [Fact]
    public void Part_2_still_loads_understand_yaml_with_the_gesture_section()
    {
        var data = UnderstandData.Load();
        Assert.Equal(0.60, data.Config.Thresholds.Confident);
    }

    [Fact]
    public void No_gesture_section_means_the_defaults()
    {
        Assert.Equal(GestureConfig.Default, GestureConfig.FromUnderstandYaml("thresholds:\n  confident: 0.6\n"));
    }

    [Fact]
    public void A_section_overrides_only_what_it_names()
    {
        var config = GestureConfig.FromUnderstandYaml("gesture:\n  deixis:\n    min_share: 0.7\n  pointer:\n    snap_radius_px: 30\n");
        Assert.Equal(0.7, config.Deixis.MinShare);
        Assert.Equal(400, config.Deixis.BeforeWordMs);
        Assert.Equal(30, config.Pointer.SnapRadiusPx);
        Assert.Equal(0.2, config.Pointer.Beta);
    }

    [Theory]
    [InlineData("gesture:\n  deixis:\n    min_shar: 0.7\n")]
    [InlineData("gesture:\n  nonsense: 1\n")]
    [InlineData("gesture:\n  deixis:\n    min_share: 1.5\n")]
    [InlineData("gesture:\n  face:\n    enter: 0.3\n    exit: 0.4\n")]
    [InlineData("gesture:\n  models:\n    devices: [TPU]\n")]
    [InlineData("gesture:\n  pointer:\n    mode: wiggle\n")]
    public void Unknown_keys_and_values_out_of_range_are_errors(string yaml) =>
        Assert.Throws<InvalidDataException>(() => GestureConfig.FromUnderstandYaml(yaml));

    // ---- The voice commands ---------------------------------------------------------------------

    private static readonly VisionPhrases Phrases = VisionPhrases.Load();

    [Theory]
    [InlineData("camera on", VisionCommand.CameraOn)]
    [InlineData("Camera off.", VisionCommand.CameraOff)]
    [InlineData("Please turn the camera off", VisionCommand.CameraOff)]
    [InlineData("gestures on", VisionCommand.GesturesOn)]
    [InlineData("Gestures off!", VisionCommand.GesturesOff)]
    [InlineData("pointer on", VisionCommand.PointerOn)]
    [InlineData("pointer off", VisionCommand.PointerOff)]
    [InlineData("Re-center.", VisionCommand.Recenter)]
    [InlineData("recentre", VisionCommand.Recenter)]
    [InlineData("Calibrate.", VisionCommand.Calibrate)]
    [InlineData("dwell on", VisionCommand.DwellOn)]
    [InlineData("Dwell off.", VisionCommand.DwellOff)]
    public void Each_command_is_heard_said_alone(string heard, VisionCommand command) => Assert.Equal(command, Phrases.Match(heard));

    [Theory]
    [InlineData("camera")]
    [InlineData("open camera")]
    [InlineData("turn the camera on in the meeting")]
    [InlineData("the pointer is off")]
    [InlineData("")]
    public void Anything_longer_or_shorter_is_not_a_command(string heard) => Assert.Null(Phrases.Match(heard));

    [Fact]
    public void Every_command_has_a_phrase_and_no_phrase_is_given_twice()
    {
        Assert.Equal(Enum.GetValues<VisionCommand>().Order(), Phrases.Commands.Values.Distinct().Order());
        Assert.Throws<InvalidDataException>(() => VisionPhrases.Parse("voice_commands:\n  camera_on: [\"camera on\"]\n  camera_off: [\"camera on\"]\n"));
        Assert.Throws<InvalidDataException>(() => VisionPhrases.Parse("voice_commands:\n  camera_on: [\"camera on\"]\n"));
        Assert.Throws<InvalidDataException>(() => VisionPhrases.Parse("voice_commands:\n  camera_up: [\"camera up\"]\n"));
    }

    [Fact]
    public void No_vision_phrase_takes_a_phrase_Part_2_already_has()
    {
        // The phrases are caught before Part 2: one that is also a commands.yaml phrase would change what it does today.
        var data = UnderstandData.Load();
        var grammar = data.Commands.Commands.SelectMany(c => c.Patterns).Select(p => VisionPhrases.Normalize(p.Text)).ToHashSet();
        Assert.DoesNotContain(Phrases.Commands.Keys, grammar.Contains);
    }

    [Fact]
    public void The_camera_hotkey_is_neither_the_mark_key_nor_uses_shift()
    {
        var hotkey = Hotkey.Parse(GestureConfig.Load().Hotkey);
        Assert.NotEqual(Hotkey.Parse(FeedbackConfig.DefaultMarkHotkey), hotkey);
        Assert.False(hotkey.Modifiers.HasFlag(HotkeyModifiers.Shift)); // Right Shift is the talk key
    }

    [Fact]
    public void Ids_are_snake_case() => Assert.Equal("camera_on", VisionPhrases.Wire(VisionCommand.CameraOn));

    // ---- What they do -------------------------------------------------------------------------

    private static VisionState State(GestureMode mode) => new(new GestureFlag(mode, false), GestureConfig.Default);

    [Fact]
    public void The_camera_starts_on_with_gesture_and_never_with_mouse()
    {
        Assert.True(State(GestureMode.Face).CameraOn);
        Assert.True(State(GestureMode.All).CameraOn);
        Assert.False(State(GestureMode.Mouse).CameraOn);
        Assert.False(State(GestureMode.Face).DwellOn);
    }

    [Fact]
    public void Camera_off_and_on_says_so_and_on_repeats_the_notice()
    {
        var state = State(GestureMode.Face);
        var off = state.Apply(VisionCommand.CameraOff);
        Assert.True(off.Changed);
        Assert.False(state.CameraOn);
        Assert.False(state.Apply(VisionCommand.CameraOff).Changed);
        var on = state.Apply(VisionCommand.CameraOn);
        Assert.Equal(VisionState.CameraNotice, on.Say);
        Assert.Equal("Camera on. No images are saved.", on.Say);
        Assert.True(state.CameraOn);
    }

    [Fact]
    public void With_mouse_the_camera_commands_only_explain()
    {
        var state = State(GestureMode.Mouse);
        foreach (var command in new[] { VisionCommand.CameraOn, VisionCommand.GesturesOn, VisionCommand.PointerOff, VisionCommand.Recenter, VisionCommand.Calibrate, VisionCommand.DwellOn })
        {
            var reply = state.Apply(command);
            Assert.False(reply.Changed);
            Assert.True(reply.Warning, command.ToString());
        }
        Assert.False(state.CameraOn);
    }

    [Fact]
    public void Gestures_off_leaves_the_pointer_on()
    {
        var state = State(GestureMode.Face);
        var reply = state.Apply(VisionCommand.GesturesOff);
        Assert.Contains("pointer keeps working", reply.Say);
        Assert.False(state.GesturesOn);
        Assert.True(state.PointerOn);
    }

    [Fact]
    public void Pointer_and_dwell_switch()
    {
        var state = State(GestureMode.Face);
        Assert.True(state.Apply(VisionCommand.PointerOff).Changed);
        Assert.False(state.PointerOn);
        Assert.True(state.Apply(VisionCommand.PointerOn).Changed);
        Assert.True(state.Apply(VisionCommand.DwellOn).Changed);
        Assert.True(state.DwellOn);
        Assert.True(state.Apply(VisionCommand.DwellOff).Changed);
        Assert.False(state.DwellOn);
    }

    [Fact]
    public void Recenter_and_calibrate_need_the_camera_on()
    {
        var state = State(GestureMode.Face);
        Assert.False(state.Apply(VisionCommand.Recenter).Warning);
        state.Apply(VisionCommand.CameraOff);
        Assert.True(state.Apply(VisionCommand.Recenter).Warning);
        Assert.True(state.Apply(VisionCommand.Calibrate).Warning);
    }

    /// <summary>The app's logs have no names in them: the button under the pointer can be a person's chat.</summary>
    [Fact]
    public void In_the_app_the_log_has_no_names()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vision-{Guid.NewGuid():N}.jsonl");
        try
        {
            using (var log = new VisionLog(path, "20261224-101500-ab12") { WithoutNames = true })
            {
                log.Write(new Intent
                {
                    TMs = 1, IntentId = 1, UtteranceId = 1, SnapshotId = 1, Source = IntentSource.VisionGesture, Kind = IntentKind.Command, Action = IntentAction.Invoke,
                    Target = new IntentTarget("c1", "Chat with Priya", "Button", "Messages"), Args = [], Confidence = 1, TStartMs = 0, TEndMs = 1,
                });
                log.Write(new VisionDeixis
                {
                    TMs = 1, Session = log.Session, UtteranceId = 1, Word = "this", WordStartMs = 0, WordEndMs = 1, FromMs = 0, ToMs = 1, Samples = 3, PointerSource = null,
                    Candidates = [new DeixisCandidate("Chat with Priya", "Button", 1)], Choice = DeixisChoice.Control, ChoiceName = "Chat with Priya", Point = null, Why = "", IntentId = 1,
                });
            }
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("Priya", text);
            Assert.Contains("\"Button\"", text); // the rest is there
            Assert.Equal(2, File.ReadAllLines(path).Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_log_writes_one_contract_line_per_message_and_settings_hold_numbers_and_names()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vision-{Guid.NewGuid():N}.jsonl");
        try
        {
            using (var log = new VisionLog(path, "20261218-101500-ab12"))
            {
                log.Write(new VisionGesture
                {
                    TMs = 1, Session = log.Session, Gesture = "raise_eyebrows", Peak = 0.8, HeldMs = 400, Outcome = GestureOutcome.Fired,
                    Reason = null, Action = "click", IntentId = 3,
                });
                Assert.Equal(1, log.Lines);
            }
            var line = File.ReadAllLines(path).Single();
            Assert.StartsWith("{\"type\":\"vision.gesture\"", line);
            var settings = VisionLog.Settings(GestureConfig.Default);
            Assert.Equal(0.6, settings["deixis"]!["min_share"]!.GetValue<double>());
            Assert.Equal("Ctrl+Alt+X", settings["hotkey"]!.GetValue<string>());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_default_log_path_is_under_demo_output_vision()
    {
        var path = VisionLog.DefaultPath("C:\\repo", "20261218-101500-ab12");
        Assert.Equal(Path.Combine("C:\\repo", "demo", "output", "vision", "20261218-101500-ab12.jsonl"), path);
    }
}
