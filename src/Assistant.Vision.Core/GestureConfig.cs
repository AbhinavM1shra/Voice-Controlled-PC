using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Vision;

/// <summary>
/// data/understand.yaml gesture: (vision lane, 18 Dec 2026). Used only when Assistant.Voice runs with --gesture.
/// Every number is a starting value from the brief, not a constant: the defaults here are the brief's, and
/// understand.yaml writes them out so they can be changed. Unknown keys are errors, as in the rest of the file.
/// </summary>
public sealed record GestureConfig
{
    /// <summary>The camera on and off. Not the brief's Ctrl+Alt+G: Word binds it (understand.yaml says more).</summary>
    public string Hotkey { get; init; } = "Ctrl+Alt+X";

    /// <summary>A vision.stats line this often.</summary>
    public double StatsEveryS { get; init; } = 5;

    /// <summary>A key or mouse button down this long is stuck: it no longer holds gestures back, until it is released.</summary>
    public int StuckKeyMs { get; init; } = 3000;

    public DeixisConfig Deixis { get; init; } = new();

    public CameraConfig Camera { get; init; } = new();

    public ModelsConfig Models { get; init; } = new();

    public PointerConfig Pointer { get; init; } = new();

    public DwellConfig Dwell { get; init; } = new();

    public CalibrationConfig Calibration { get; init; } = new();

    public FaceConfig Face { get; init; } = new();

    public HandsConfig Hands { get; init; } = new();

    public PerformanceConfig Performance { get; init; } = new();

    /// <summary>The brief's values.</summary>
    public static GestureConfig Default { get; } = new();

    /// <summary>
    /// The gesture: section of understand.yaml's text; the defaults when there is none. Throws
    /// <see cref="InvalidDataException"/> for an unknown key or a value out of range.
    /// </summary>
    public static GestureConfig FromUnderstandYaml(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root) return Default;
        if (!root.Children.TryGetValue(new YamlScalarNode("gesture"), out var section) || section is not YamlMappingNode) return Default;
        var text = new StringWriter();
        new YamlStream(new YamlDocument(section)).Save(text, assignAnchors: false);
        GestureConfig config;
        try
        {
            config = Yaml.Deserialize<GestureConfig>(text.ToString().TrimEnd('.', '\n', '\r')) ?? Default;
        }
        catch (YamlException e)
        {
            throw new InvalidDataException($"understand.yaml gesture: {e.InnerException?.Message ?? e.Message}", e);
        }
        config.Check();
        return config;
    }

    /// <summary>understand.yaml next to the app (data/understand.yaml), or the defaults when it has no gesture: section.</summary>
    public static GestureConfig Load(string? path = null) =>
        FromUnderstandYaml(File.ReadAllText(path ?? Path.Combine(AppContext.BaseDirectory, "data", "understand.yaml")));

    private static IDeserializer Yaml { get; } = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    /// <summary>Range checks; the message names the key.</summary>
    public void Check()
    {
        Positive(StatsEveryS, "stats_every_s");
        Positive(StuckKeyMs, "stuck_key_ms");
        Deixis.Check();
        Camera.Check();
        Models.Check();
        Pointer.Check();
        Dwell.Check();
        Calibration.Check();
        Face.Check();
        Hands.Check();
        Performance.Check();
    }

    internal static void Positive(double value, string key)
    {
        if (!(value > 0)) throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"understand.yaml gesture.{key} must be more than 0, not {value}."));
    }

    internal static void Unit(double value, string key)
    {
        if (value is < 0 or > 1 || double.IsNaN(value)) throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"understand.yaml gesture.{key} must be from 0 to 1, not {value}."));
    }

    internal static void NotNegative(double value, string key)
    {
        if (!(value >= 0)) throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"understand.yaml gesture.{key} must be 0 or more, not {value}."));
    }
}

/// <summary>gesture.deixis: "click this" and "scroll here" (Step 2).</summary>
public sealed record DeixisConfig
{
    /// <summary>The pointer window starts this long before the word.</summary>
    public int BeforeWordMs { get; init; } = 400;

    /// <summary>The control under the pointer longest wins if it has at least this share of the window; otherwise ask.</summary>
    public double MinShare { get; init; } = 0.60;

    /// <summary>Pointer history kept.</summary>
    public double HistoryS { get; init; } = 10;

    /// <summary>Pointer samples a second.</summary>
    public int SampleHz { get; init; } = 60;

    /// <summary>The live controls are read again this long after the last UI Automation event.</summary>
    public int ControlsDebounceMs { get; init; } = 150;

    internal void Check()
    {
        GestureConfig.NotNegative(BeforeWordMs, "deixis.before_word_ms");
        GestureConfig.Unit(MinShare, "deixis.min_share");
        GestureConfig.Positive(HistoryS, "deixis.history_s");
        GestureConfig.Positive(SampleHz, "deixis.sample_hz");
        GestureConfig.Positive(ControlsDebounceMs, "deixis.controls_debounce_ms");
    }
}

/// <summary>gesture.camera (Step 3).</summary>
public sealed record CameraConfig
{
    /// <summary>"front": the built-in front camera; anything else: part of the camera's name.</summary>
    public string Name { get; init; } = "front";

    public int Width { get; init; } = 640;

    public int Height { get; init; } = 480;

    public int Fps { get; init; } = 30;

    /// <summary>Shared mode (a Teams or Zoom call keeps working) is kept only at this frame rate or more; else exclusive.</summary>
    public double MinSharedFps { get; init; } = 15;

    /// <summary>The camera goes off after this long with no face (Step 9).</summary>
    public double IdleOffMinutes { get; init; } = 5;

    internal void Check()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidDataException("understand.yaml gesture.camera.name is empty.");
        GestureConfig.Positive(Width, "camera.width");
        GestureConfig.Positive(Height, "camera.height");
        GestureConfig.Positive(Fps, "camera.fps");
        GestureConfig.Positive(MinSharedFps, "camera.min_shared_fps");
        GestureConfig.Positive(IdleOffMinutes, "camera.idle_off_minutes");
    }
}

/// <summary>gesture.models (Step 3).</summary>
public sealed record ModelsConfig
{
    /// <summary>Where scripts/get-vision-models.ps1 puts the models (git-ignored), from the top of the repo.</summary>
    public string Folder { get; init; } = "models/vision";

    /// <summary>Each model loads on the first of these that works.</summary>
    public List<string> Devices { get; init; } = ["NPU", "GPU", "CPU"];

    /// <summary>OpenVINO's compiled-model cache, so the NPU compile happens once.</summary>
    public string CacheFolder { get; init; } = "models/vision/cache";

    /// <summary>The face detector runs again when the landmark model's face presence drops below this.</summary>
    public double FaceRedetectBelow { get; init; } = 0.5;

    /// <summary>While a face is followed, the detector still runs every this many frames to count the faces in view (two faces: no gestures).</summary>
    public int FaceRecountFrames { get; init; } = 15;

    /// <summary>Development only: a local video for tools/vision-check (never committed); empty: none.</summary>
    public string CheckVideo { get; init; } = "";

    internal void Check()
    {
        if (Devices.Count == 0) throw new InvalidDataException("understand.yaml gesture.models.devices is empty.");
        foreach (var d in Devices.Where(d => d is not ("NPU" or "GPU" or "CPU")))
            throw new InvalidDataException($"understand.yaml gesture.models.devices: '{d}' is not NPU, GPU or CPU.");
        GestureConfig.Unit(FaceRedetectBelow, "models.face_redetect_below");
        GestureConfig.Positive(FaceRecountFrames, "models.face_recount_frames");
    }
}

/// <summary>gesture.pointer (Step 4).</summary>
public sealed record PointerConfig
{
    /// <summary>absolute (head direction maps to a screen point) or joystick (outside a dead zone, the angle sets the speed).</summary>
    public string Mode { get; init; } = "absolute";

    /// <summary>The calibrated range covers the primary screen plus this much on each side.</summary>
    public double Margin { get; init; } = 0.10;

    /// <summary>1€ filter, degrees: the cutoff at rest (Hz).</summary>
    public double MinCutoffHz { get; init; } = 0.2;

    /// <summary>1€ filter: how fast the cutoff rises with speed.</summary>
    public double Beta { get; init; } = 0.2;

    /// <summary>1€ filter: the cutoff for the speed estimate (Hz).</summary>
    public double DCutoffHz { get; init; } = 1.0;

    /// <summary>The Kalman filter before the 1€ filter (<see cref="KalmanFilter"/>): how far a resting head drifts, degrees per square root of a second.</summary>
    public double KalmanDriftDeg { get; init; } = 1.0;

    /// <summary>The Kalman filter: the camera's noise in the head angle, degrees (0: the 1€ filter alone).</summary>
    public double KalmanNoiseDeg { get; init; } = 0.3;

    /// <summary>0-1: more steadiness lowers min_cutoff and beta together; 0.5 keeps them as written.</summary>
    public double Steadiness { get; init; } = 0.5;

    /// <summary>A control this close to the pointer (to its rectangle) is the target.</summary>
    public double SnapRadiusPx { get; init; } = 48;

    /// <summary>The target changes only when another control is this much closer (0.25: 25%).</summary>
    public double SnapSwitch { get; init; } = 0.25;

    /// <summary>Cursor moves a second at most.</summary>
    public int RateHz { get; init; } = 60;

    /// <summary>Joystick mode: no movement within this angle of neutral.</summary>
    public double JoystickDeadZoneDeg { get; init; } = 3;

    /// <summary>Joystick mode: pixels a second per degree outside the dead zone.</summary>
    public double JoystickSpeed { get; init; } = 60;

    /// <summary>The mouse moved by hand: the head leaves the cursor alone for this long.</summary>
    public int MouseYieldMs { get; init; } = 1000;

    /// <summary>The overlay shows a fired gesture's name this long.</summary>
    public int LabelMs { get; init; } = 600;

    internal void Check()
    {
        if (Mode is not ("absolute" or "joystick")) throw new InvalidDataException($"understand.yaml gesture.pointer.mode is absolute or joystick, not '{Mode}'.");
        GestureConfig.NotNegative(Margin, "pointer.margin");
        GestureConfig.Positive(MinCutoffHz, "pointer.min_cutoff_hz");
        GestureConfig.NotNegative(Beta, "pointer.beta");
        GestureConfig.Positive(DCutoffHz, "pointer.d_cutoff_hz");
        GestureConfig.Positive(KalmanDriftDeg, "pointer.kalman_drift_deg");
        GestureConfig.NotNegative(KalmanNoiseDeg, "pointer.kalman_noise_deg");
        GestureConfig.Unit(Steadiness, "pointer.steadiness");
        GestureConfig.NotNegative(SnapRadiusPx, "pointer.snap_radius_px");
        GestureConfig.Unit(SnapSwitch, "pointer.snap_switch");
        GestureConfig.Positive(RateHz, "pointer.rate_hz");
        GestureConfig.NotNegative(JoystickDeadZoneDeg, "pointer.joystick_dead_zone_deg");
        GestureConfig.Positive(JoystickSpeed, "pointer.joystick_speed");
        GestureConfig.NotNegative(MouseYieldMs, "pointer.mouse_yield_ms");
        GestureConfig.Positive(LabelMs, "pointer.label_ms");
    }
}

/// <summary>gesture.dwell (Step 4).</summary>
public sealed record DwellConfig
{
    /// <summary>Off by default; "dwell on" turns it on.</summary>
    public bool Enabled { get; init; }

    /// <summary>Snapped and moving less than this...</summary>
    public double StillPx { get; init; } = 15;

    /// <summary>...for this long clicks.</summary>
    public int HoldMs { get; init; } = 1000;

    internal void Check()
    {
        GestureConfig.Positive(StillPx, "dwell.still_px");
        GestureConfig.Positive(HoldMs, "dwell.hold_ms");
    }
}

/// <summary>gesture.calibration (Steps 4 and 5).</summary>
public sealed record CalibrationConfig
{
    /// <summary>How long each point (centre, corners) is looked at.</summary>
    public int HoldMs { get; init; } = 1000;

    /// <summary>Before that, this long to turn the head to the point.</summary>
    public int SettleMs { get; init; } = 800;

    /// <summary>Before calibration: degrees of yaw from the centre to each side of the screen.</summary>
    public double DefaultYawRangeDeg { get; init; } = 15;

    /// <summary>Before calibration: degrees of pitch from the centre to the top and the bottom.</summary>
    public double DefaultPitchRangeDeg { get; init; } = 10;

    /// <summary>Calibration fails when the head turned less than this towards a side.</summary>
    public double MinRangeDeg { get; init; } = 4;

    /// <summary>Each gesture is shown this many times.</summary>
    public int GestureRepeats { get; init; } = 2;

    /// <summary>A gesture whose calibrated maximum is less than this above neutral cannot be made: it is skipped.</summary>
    public double MinGestureRange { get; init; } = 0.15;

    /// <summary>Gesture calibration: the face at rest this long before each gesture ...</summary>
    public int GestureRestMs { get; init; } = 1200;

    /// <summary>... then the gesture made and held this long.</summary>
    public int GestureMakeMs { get; init; } = 1800;

    internal void Check()
    {
        GestureConfig.Positive(HoldMs, "calibration.hold_ms");
        GestureConfig.NotNegative(SettleMs, "calibration.settle_ms");
        GestureConfig.Positive(DefaultYawRangeDeg, "calibration.default_yaw_range_deg");
        GestureConfig.Positive(DefaultPitchRangeDeg, "calibration.default_pitch_range_deg");
        GestureConfig.Positive(MinRangeDeg, "calibration.min_range_deg");
        GestureConfig.Positive(GestureRepeats, "calibration.gesture_repeats");
        GestureConfig.Unit(MinGestureRange, "calibration.min_gesture_range");
        GestureConfig.Positive(GestureRestMs, "calibration.gesture_rest_ms");
        GestureConfig.Positive(GestureMakeMs, "calibration.gesture_make_ms");
    }
}

/// <summary>gesture.face (Step 5).</summary>
public sealed record FaceConfig
{
    /// <summary>A gesture starts above this fraction of the user's own range (neutral to maximum).</summary>
    public double Enter { get; init; } = 0.6;

    /// <summary>...and is idle again only below this.</summary>
    public double Exit { get; init; } = 0.35;

    /// <summary>After firing, nothing for this long.</summary>
    public int RefractoryMs { get; init; } = 800;

    /// <summary>Exactly one face, with at least this presence score.</summary>
    public double MinPresence { get; init; } = 0.7;

    /// <summary>Just before the gesture the face was turned less than this from the camera, or from where the user looks at rest.</summary>
    public double MaxTurnDeg { get; init; } = 30;

    /// <summary>... and while it is made less than this: raised eyebrows go with a raised head (<see cref="FaceAttention"/>).</summary>
    public double MaxTurnMadeDeg { get; init; } = 45;

    /// <summary>... and never more than this from the camera: from the side the face can't be read.</summary>
    public double MaxTurnCameraDeg { get; init; } = 60;

    /// <summary>The mouth's scores move this much in 0.7 s when the user speaks, all added up (recordings: 0.34 or more in 9 of 10 moments of speech, 0.18 at rest).</summary>
    public double MouthMoves { get; init; } = 0.35;

    /// <summary>Nobody speaking now or in this many ms before.</summary>
    public int QuietAfterSpeechMs { get; init; } = 300;

    /// <summary>Step 9: no face gesture fires this long after the user's own key, mouse button or mouse move.</summary>
    public int QuietAfterInputMs { get; init; } = 1000;

    /// <summary>A click with no snapped control clicks at the pointer only if it has been still this long.</summary>
    public int ClickStillMs { get; init; } = 300;

    /// <summary>"Still" for that: moving less than this.</summary>
    public double ClickStillPx { get; init; } = 15;

    /// <summary>A gesture's confidence runs from this (peak at enter) ...</summary>
    public double ConfidenceLow { get; init; } = 0.85;

    /// <summary>... to this (peak at the user's maximum).</summary>
    public double ConfidenceHigh { get; init; } = 1.0;

    /// <summary>How long each face gesture (gestures.yaml face_gestures) is held before it fires.</summary>
    public Dictionary<string, int> HoldMs { get; init; } = new(StringComparer.Ordinal)
    {
        ["raise_eyebrows"] = 400,
        ["mouth_left"] = 500,
        ["mouth_right"] = 500,
        ["open_mouth"] = 600,
        ["smile"] = 700,
        ["tilt_right"] = 500,
        ["tilt_left"] = 500,
    };

    /// <summary>A head tilt held on scrolls again this often.</summary>
    public int ScrollEveryMs { get; init; } = 400;

    /// <summary>Wheel notches each scroll.</summary>
    public int ScrollNotches { get; init; } = 2;

    /// <summary>Smile: the microphone stays open this long for speech to start, then closes again.</summary>
    public int ListenWaitMs { get; init; } = 8000;

    /// <summary>21 Dec 2026: two quick blinks click at the pointer.</summary>
    public DoubleBlinkConfig DoubleBlink { get; init; } = new();

    internal void Check()
    {
        foreach (var (id, ms) in HoldMs) GestureConfig.Positive(ms, $"face.hold_ms.{id}");
        GestureConfig.Positive(ScrollEveryMs, "face.scroll_every_ms");
        GestureConfig.Positive(ScrollNotches, "face.scroll_notches");
        GestureConfig.Positive(ListenWaitMs, "face.listen_wait_ms");
        DoubleBlink.Check();
        GestureConfig.Unit(Enter, "face.enter");
        GestureConfig.Unit(Exit, "face.exit");
        if (Exit >= Enter) throw new InvalidDataException("understand.yaml gesture.face.exit must be below face.enter.");
        GestureConfig.NotNegative(RefractoryMs, "face.refractory_ms");
        GestureConfig.Unit(MinPresence, "face.min_presence");
        GestureConfig.Positive(MaxTurnDeg, "face.max_turn_deg");
        GestureConfig.Positive(MaxTurnMadeDeg, "face.max_turn_made_deg");
        GestureConfig.Positive(MaxTurnCameraDeg, "face.max_turn_camera_deg");
        GestureConfig.Positive(MouthMoves, "face.mouth_moves");
        GestureConfig.NotNegative(QuietAfterSpeechMs, "face.quiet_after_speech_ms");
        GestureConfig.NotNegative(QuietAfterInputMs, "face.quiet_after_input_ms");
        GestureConfig.NotNegative(ClickStillMs, "face.click_still_ms");
        GestureConfig.Positive(ClickStillPx, "face.click_still_px");
        GestureConfig.Unit(ConfidenceLow, "face.confidence_low");
        GestureConfig.Unit(ConfidenceHigh, "face.confidence_high");
        if (ConfidenceHigh < ConfidenceLow) throw new InvalidDataException("understand.yaml gesture.face.confidence_high must not be below confidence_low.");
    }
}

/// <summary>gesture.hands (Step 6: --gesture=all and --gesture=hands).</summary>
public sealed record HandsConfig
{
    /// <summary>The gesture recognizer's score a hand gesture needs.</summary>
    public double MinScore { get; init; } = 0.6;

    /// <summary>The hand landmark model's presence a hand needs.</summary>
    public double MinPresence { get; init; } = 0.5;

    /// <summary>A pinch: thumb tip to index tip, divided by the hand's size, below this.</summary>
    public double PinchEnter { get; init; } = 0.25;

    /// <summary>...and open again above this.</summary>
    public double PinchExit { get; init; } = 0.35;

    /// <summary>A pinch held this long clicks.</summary>
    public int PinchClickMs { get; init; } = 150;

    /// <summary>A pinch held this long presses the mouse button (drag); opening it lets go.</summary>
    public int PinchDragMs { get; init; } = 600;

    /// <summary>After a hand gesture fires, nothing for this long.</summary>
    public int RefractoryMs { get; init; } = 800;

    /// <summary>Step 9: no hand gesture fires this long after the user's own key, mouse button or mouse move (hands on the keyboard look like pinches).</summary>
    public int QuietAfterInputMs { get; init; } = 1500;

    /// <summary>--gesture=hands: the face detector looks for a face this often (hand gestures need one; no face for camera.idle_off_minutes turns the camera off).</summary>
    public int FaceCheckMs { get; init; } = 500;

    /// <summary>
    /// --gesture=hands: the pinch clicks and drags at the mouse pointer. Off by default (21 Dec 2026): the first live
    /// run read hands at the keyboard as a pinch, and there it would click wherever the mouse is. On again once the
    /// engage guards (hand raised, palm to the camera, pose held) are in.
    /// </summary>
    public bool PinchWithMouse { get; init; }

    /// <summary>--gesture=hands: the console says what the camera sees of the hand once it holds this long (0: never).</summary>
    public int SeenHoldMs { get; init; } = 300;

    // ---- Touchpad gestures (--gesture=hands, 21 Dec 2026) ----

    /// <summary>A finger is up when its tip is this many times as far from the wrist as its middle joint (straight about 1.35, bent under 1.1).</summary>
    public double FingerUpRatio { get; init; } = 1.2;

    /// <summary>
    /// A new pose counts once seen this long (21 Dec 2026: in fast moves the ring finger was misread as bent for one or
    /// two frames, which ended the three-finger pose and let a return stroke swipe the other way).
    /// </summary>
    public int PoseConfirmMs { get; init; } = 100;

    /// <summary>A pose held this long before it does anything (as fingers landing on the pad).</summary>
    public int EngageMs { get; init; } = 120;

    /// <summary>Fingers (or the thumb) point up, down, right or left when within this many degrees of straight.</summary>
    public double PointAngle { get; init; } = 35;

    /// <summary>One-finger scroll: pointing up or down this long before the first notch.</summary>
    public int ScrollStartMs { get; init; } = 250;

    /// <summary>One-finger scroll: then a wheel notch this often while they point that way ...</summary>
    public int ScrollEveryMs { get; init; } = 180;

    /// <summary>... and this often once they have scrolled for <see cref="ScrollFastAfterMs"/>.</summary>
    public int ScrollFastEveryMs { get; init; } = 70;

    public int ScrollFastAfterMs { get; init; } = 1500;

    /// <summary>One finger scrolls at most this long; then the hand has to come down first (27 Dec 2026).</summary>
    public int ScrollLongestMs { get; init; } = 12_000;

    /// <summary>
    /// 22 Dec 2026: thumbs up / down with no question open change the volume (see <see cref="ThumbRules"/>). False: they
    /// only answer questions.
    /// </summary>
    public bool Volume { get; init; } = true;

    /// <summary>The thumb held this long before the first volume step ...</summary>
    public int VolumeStartMs { get; init; } = 500;

    /// <summary>... then a step this often while it is held ...</summary>
    public int VolumeEveryMs { get; init; } = 150;

    /// <summary>... of this many percent.</summary>
    public int VolumeStep { get; init; } = 2;

    /// <summary>A thumb that comes up this soon after a question went does nothing (an answer that came too late).</summary>
    public int VolumeAfterQuestionMs { get; init; } = 2000;

    /// <summary>The little finger alone up this long: mute, or sound again; once a hold (0: off).</summary>
    public int MuteHoldMs { get; init; } = 1000;

    /// <summary>
    /// 22 Dec 2026: two fingers held pointing up / down this long go to the top / the end of the page (Ctrl+Home, Ctrl+End),
    /// once a hold. 0: two fingers scroll as one does.
    /// </summary>
    public int PageHoldMs { get; init; } = 800;

    /// <summary>Two fingers pointing right / left: the next tab / the tab before after pointing this long ...</summary>
    public int TabHoldMs { get; init; } = 800;

    /// <summary>... and again this often while they point (0: once).</summary>
    public int TabRepeatMs { get; init; } = 1000;

    /// <summary>Four fingers held straight up (Task View) or pointing down (the desktop) this long; once a hold.</summary>
    public int FourHoldMs { get; init; } = 800;

    /// <summary>The thumb pointing left (back) or right (forward) this long; once a hold.</summary>
    public int ThumbHoldMs { get; init; } = 800;

    /// <summary>21 Dec 2026: the rock sign held copies (Ctrl+C), the "call me" sign held pastes (Ctrl+V).</summary>
    public bool CopyPaste { get; init; } = true;

    /// <summary>The rock sign held this long: copy.</summary>
    public int CopyHoldMs { get; init; } = 1000;

    /// <summary>The "call me" sign held this long: paste (it changes the document: as long as copy, and once a hold).</summary>
    public int PasteHoldMs { get; init; } = 1000;

    /// <summary>21 Dec 2026: the index finger up and the thumb out (an L), held, then opened / closed: zoom (see <see cref="PinchZoom"/>).</summary>
    public bool Zoom { get; init; } = true;

    /// <summary>The thumb counts as out for the L at this (thumb tip to middle finger base over palm length).</summary>
    public double ZoomThumbOut { get; init; } = 1.0;

    /// <summary>The L held this long starts the zoom.</summary>
    public int ZoomArmMs { get; init; } = 700;

    /// <summary>The thumb and index tips this much further apart (pinch over palm length): a notch in; closer: out.</summary>
    public double ZoomStep { get; init; } = 0.15;


    /// <summary>
    /// Where zoom works: the window in front's process name or title contains one of these (case ignored). Elsewhere
    /// (a browser page) Ctrl+wheel would zoom the whole page, so the gesture is held back. The user's list to edit.
    /// </summary>
    public List<string> ZoomApps { get; init; } = ["Maps", "Photos"];

    /// <summary>
    /// The thumb points left or right at this many degrees or more from straight up or down (the user's fifth run:
    /// sideways at 45-72 degrees, thumbs up at 17-39).
    /// </summary>
    public double ThumbAngle { get; init; } = 45;

    /// <summary>
    /// Four fingers held up (down): within this many degrees of straight up (down). A left hand leant 30-55, but a right
    /// hand rests at -51 at the end of a pivoting swipe, its little finger up: wider makes Task View mid-swipe.
    /// </summary>
    public double FourAngle { get; init; } = 40;

    /// <summary>The index finger alone scrolls (pointing up / down); sideways it does nothing.</summary>
    public bool OneFinger { get; init; } = true;

    /// <summary>21 Dec 2026: the index finger wagged scrolls, a notch a stroke (see <see cref="FingerWag"/>).</summary>
    public bool Wag { get; init; } = true;

    /// <summary>A wag's stroke: the finger turns back after moving at least this many degrees (the user's: about 50).</summary>
    public double WagMinDeg { get; init; } = 25;

    /// <summary>
    /// A wag scrolls once this many strokes came within wag_window_ms (then a notch a stroke). 3 let stray finger moves
    /// in earlier runs scroll (7 the wrong way in one); 4 kept 89% of the user's wag notches and none the wrong way.
    /// </summary>
    public int WagTurns { get; init; } = 4;

    /// <summary>The window for the strokes, and for where the finger points on average.</summary>
    public int WagWindowMs { get; init; } = 1200;

    /// <summary>The index finger counts for a wag at this straightness or more (bent forward it reads 1.1-1.2).</summary>
    public double WagMinRatio { get; init; } = 1.0;

    /// <summary>A stroke counts too when the finger's straightness comes back this much (fingertip down: 1.2-1.45 a stroke).</summary>
    public double WagMinSwing { get; init; } = 0.12;

    /// <summary>A wag whose finger, at its straightest, points within this many degrees of up scrolls up (the user's: 20-80).</summary>
    public double WagUpMaxDeg { get; init; } = 85;

    /// <summary>... and this many or more from up (fingertip down, sideways-down) scrolls down (the user's: 100-170); between, nothing.</summary>
    public double WagDownMinDeg { get; init; } = 97;

    /// <summary>
    /// A hold (four fingers, the thumb) fires again only after the hand has left it this long (the user's fourth run:
    /// the thumb read out of its zone for 0.25-0.3 s and back went twice).
    /// </summary>
    public int HoldAgainMs { get; init; } = 500;

    /// <summary>Four fingers pointing down: every finger at least this ratio ... (they read lower than pointing up)</summary>
    public double FourDownMinRatio { get; init; } = 1.05;

    /// <summary>... and on average this.</summary>
    public double FourDownMeanRatio { get; init; } = 1.15;

    /// <summary>
    /// No swipe while the fingers point more than this many degrees from straight up: a hand turning over (fingers up to
    /// down) moves its palm sideways. A swipe pivots at the wrist, the fingers swinging up to about 70 degrees.
    /// </summary>
    public double SwipeMaxAngle { get; init; } = 110;

    /// <summary>
    /// The thumb is out (with the four fingers folded, the thumb pose) when its tip is this many palm lengths from the
    /// middle finger's base (tucked into a fist about 0.3-0.6, out to the side about 1.1).
    /// </summary>
    public double ThumbOutRatio { get; init; } = 0.8;

    /// <summary>Swipes: the hand rests (where a swipe starts) when it stays within this many palm sizes ...</summary>
    public double SwipeStillRange { get; init; } = 0.1;

    /// <summary>... for this long.</summary>
    public int SwipeStillMs { get; init; } = 200;

    /// <summary>A swipe: the hand this many palm sizes from where it rested (0.35 since the user's fifth run: strokes of 0.35-0.45) ...</summary>
    public double SwipeDistance { get; init; } = 0.35;

    /// <summary>... within this long of leaving it ...</summary>
    public int SwipeMs { get; init; } = 800;

    /// <summary>... and this many times as far one way (sideways, or up and down) as the other.</summary>
    public double SwipeDominance { get; init; } = 1.5;

    /// <summary>
    /// After a swipe, the opposite swipe is held back this long: the way back of a hand that rested at the far end
    /// (2000 since the user's third run, where the way back often came 1.4-1.7 s after the swipe).
    /// </summary>
    public int SwipeReverseMs { get; init; } = 2000;

    /// <summary>A swipe the camera loses (the hand vanished, too fast to follow): this many palm sizes from where it rested ...</summary>
    public double FlickMin { get; init; } = 0.2;

    /// <summary>... ending at this many palm sizes a second or more.</summary>
    public double FlickSpeed { get; init; } = 1.2;

    /// <summary>The camera's image is mirrored (left and right as in a mirror); most are not.</summary>
    public bool CameraMirrored { get; init; }

    /// <summary>--gesture=hands: a face seen this recently still counts (the raised hand often hides the face from the detector).</summary>
    public int FaceGraceMs { get; init; } = 3000;

    /// <summary>
    /// --gesture=hands: hand gestures need a face in view. Off by default (21 Dec 2026): sitting back to make room for
    /// the hand, the user's face was too small for the short-range face detector for 60 s of a 65 s run, and 8 of 12
    /// gestures were held back. The poses are deliberate, and the user's own keyboard and mouse still hold them back.
    /// </summary>
    public bool NeedFace { get; init; }

    /// <summary>How long each classifier gesture is held before it fires.</summary>
    public Dictionary<string, int> HoldMs { get; init; } = new(StringComparer.Ordinal)
    {
        ["open_palm"] = 400,
        ["thumbs_up"] = 500,
        ["thumbs_down"] = 500,
    };

    internal void Check()
    {
        foreach (var (id, ms) in HoldMs)
        {
            if (id is not ("open_palm" or "thumbs_up" or "thumbs_down")) throw new InvalidDataException($"understand.yaml gesture.hands.hold_ms.{id}: the hand gestures are open_palm, thumbs_up and thumbs_down.");
            GestureConfig.Positive(ms, $"hands.hold_ms.{id}");
        }
        GestureConfig.Unit(MinScore, "hands.min_score");
        GestureConfig.Unit(MinPresence, "hands.min_presence");
        GestureConfig.Positive(PinchEnter, "hands.pinch_enter");
        if (PinchExit <= PinchEnter) throw new InvalidDataException("understand.yaml gesture.hands.pinch_exit must be above pinch_enter.");
        GestureConfig.Positive(PinchClickMs, "hands.pinch_click_ms");
        if (PinchDragMs <= PinchClickMs) throw new InvalidDataException("understand.yaml gesture.hands.pinch_drag_ms must be above pinch_click_ms.");
        GestureConfig.NotNegative(RefractoryMs, "hands.refractory_ms");
        GestureConfig.NotNegative(QuietAfterInputMs, "hands.quiet_after_input_ms");
        GestureConfig.Positive(FaceCheckMs, "hands.face_check_ms");
        GestureConfig.NotNegative(SeenHoldMs, "hands.seen_hold_ms");
        GestureConfig.Positive(FingerUpRatio, "hands.finger_up_ratio");
        GestureConfig.NotNegative(PoseConfirmMs, "hands.pose_confirm_ms");
        GestureConfig.NotNegative(EngageMs, "hands.engage_ms");
        if (PointAngle is <= 0 or >= 45) throw new InvalidDataException("understand.yaml gesture.hands.point_angle is between 0 and 45 degrees.");
        GestureConfig.NotNegative(PageHoldMs, "hands.page_hold_ms");
        GestureConfig.Positive(VolumeStartMs, "hands.volume_start_ms");
        GestureConfig.Positive(VolumeEveryMs, "hands.volume_every_ms");
        GestureConfig.Positive(VolumeStep, "hands.volume_step");
        GestureConfig.NotNegative(VolumeAfterQuestionMs, "hands.volume_after_question_ms");
        GestureConfig.NotNegative(MuteHoldMs, "hands.mute_hold_ms");
        GestureConfig.Positive(TabHoldMs, "hands.tab_hold_ms");
        GestureConfig.NotNegative(TabRepeatMs, "hands.tab_repeat_ms");
        GestureConfig.Positive(FourHoldMs, "hands.four_hold_ms");
        GestureConfig.Positive(ThumbHoldMs, "hands.thumb_hold_ms");
        GestureConfig.Positive(CopyHoldMs, "hands.copy_hold_ms");
        GestureConfig.Positive(PasteHoldMs, "hands.paste_hold_ms");
        GestureConfig.Positive(ZoomThumbOut, "hands.zoom_thumb_out");
        GestureConfig.Positive(ZoomArmMs, "hands.zoom_arm_ms");
        GestureConfig.Positive(ZoomStep, "hands.zoom_step");
        if (ThumbAngle is <= 0 or >= 90) throw new InvalidDataException("understand.yaml gesture.hands.thumb_angle is between 0 and 90 degrees.");
        if (FourAngle is <= 0 or >= 90) throw new InvalidDataException("understand.yaml gesture.hands.four_angle is between 0 and 90 degrees.");
        GestureConfig.NotNegative(HoldAgainMs, "hands.hold_again_ms");
        GestureConfig.Positive(FourDownMinRatio, "hands.four_down_min_ratio");
        GestureConfig.Positive(FourDownMeanRatio, "hands.four_down_mean_ratio");
        if (SwipeMaxAngle is <= 0 or > 180) throw new InvalidDataException("understand.yaml gesture.hands.swipe_max_angle is between 0 and 180 degrees.");
        GestureConfig.Positive(ThumbOutRatio, "hands.thumb_out_ratio");
        GestureConfig.NotNegative(ScrollStartMs, "hands.scroll_start_ms");
        GestureConfig.Positive(ScrollEveryMs, "hands.scroll_every_ms");
        GestureConfig.Positive(ScrollFastEveryMs, "hands.scroll_fast_every_ms");
        GestureConfig.NotNegative(ScrollFastAfterMs, "hands.scroll_fast_after_ms");
        GestureConfig.Positive(ScrollLongestMs, "hands.scroll_longest_ms");
        GestureConfig.Positive(SwipeStillRange, "hands.swipe_still_range");
        GestureConfig.Positive(SwipeStillMs, "hands.swipe_still_ms");
        GestureConfig.Positive(SwipeDistance, "hands.swipe_distance");
        GestureConfig.Positive(SwipeMs, "hands.swipe_ms");
        if (SwipeDominance < 1) throw new InvalidDataException("understand.yaml gesture.hands.swipe_dominance is 1 or more.");
        GestureConfig.NotNegative(SwipeReverseMs, "hands.swipe_reverse_ms");
        GestureConfig.Positive(FlickMin, "hands.flick_min");
        GestureConfig.Positive(FlickSpeed, "hands.flick_speed");
        GestureConfig.NotNegative(FaceGraceMs, "hands.face_grace_ms");
        GestureConfig.Positive(WagMinDeg, "hands.wag_min_deg");
        if (WagTurns < 2) throw new InvalidDataException("understand.yaml gesture.hands.wag_turns is 2 or more.");
        GestureConfig.Positive(WagWindowMs, "hands.wag_window_ms");
        GestureConfig.Positive(WagMinRatio, "hands.wag_min_ratio");
        GestureConfig.Positive(WagMinSwing, "hands.wag_min_swing");
        if (WagUpMaxDeg <= 0 || WagDownMinDeg <= WagUpMaxDeg || WagDownMinDeg > 180)
            throw new InvalidDataException("understand.yaml gesture.hands.wag_up_max_deg is above 0 and below wag_down_min_deg, at most 180.");
    }
}

/// <summary>gesture.performance (Step 9).</summary>
public sealed record PerformanceConfig
{
    /// <summary>The face pipeline's goal.</summary>
    public double TargetFps { get; init; } = 25;

    /// <summary>While speech is active and the decoder is slowed, the camera drops to this.</summary>
    public double SpeechFps { get; init; } = 15;

    /// <summary>The decoder counts as slowed when it is this much slower than with the camera off.</summary>
    public double DecodeSlowdownMs { get; init; } = 20;

    /// <summary>Parakeet's decode without the camera: this many ms, plus decode_ms_per_audio_s a second of audio (2200 utterances).</summary>
    public double DecodeBaseMs { get; init; } = 240;

    /// <summary>...and this many ms for each second of audio.</summary>
    public double DecodeMsPerAudioS { get; init; } = 100;

    /// <summary>The decode slowdown is the median of this many utterances decoded with the camera on.</summary>
    public int DecodeWindow { get; init; } = 8;

    /// <summary>A step-down is undone after this long with fast frames and decodes.</summary>
    public double StepUpAfterS { get; init; } = 60;

    /// <summary>Jitter: a second whose cursor positions stay within this many px is "at rest".</summary>
    public double JitterRestPx { get; init; } = 25;

    internal void Check()
    {
        GestureConfig.NotNegative(DecodeBaseMs, "performance.decode_base_ms");
        GestureConfig.NotNegative(DecodeMsPerAudioS, "performance.decode_ms_per_audio_s");
        if (DecodeWindow < 3) throw new InvalidDataException("understand.yaml gesture.performance.decode_window must be 3 or more.");
        GestureConfig.Positive(StepUpAfterS, "performance.step_up_after_s");
        GestureConfig.Positive(JitterRestPx, "performance.jitter_rest_px");
        GestureConfig.Positive(TargetFps, "performance.target_fps");
        GestureConfig.Positive(SpeechFps, "performance.speech_fps");
        GestureConfig.NotNegative(DecodeSlowdownMs, "performance.decode_slowdown_ms");
    }
}
