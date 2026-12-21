using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Assistant.Contracts;

// ---- Vision lane (gesture control, 18 Dec 2026) ---------------------------------------------
// Written only when Assistant.Voice runs with --gesture, and only to demo/output/vision/<session>.jsonl.
// Numbers only: no camera images, no face images or embeddings, ever. See CONTRACT-CHANGES.md "Vision lane".

/// <summary>vision.session event: the lane started, ended, or a setting changed (a voice command, the hotkey).</summary>
public enum VisionEvent { Start, End, Change }

/// <summary>vision.gesture outcome.</summary>
public enum GestureOutcome { Fired, Suppressed }

/// <summary>Why a gesture held long enough did not fire (vision.gesture reason).</summary>
public enum GestureSuppressed
{
    /// <summary>Someone is speaking, or spoke in the last face.quiet_after_speech_ms.</summary>
    Speaking,
    NoFace,
    /// <summary>More than one face in view.</summary>
    TwoFaces,
    /// <summary>The face is turned more than face.max_turn_deg from the camera, or its presence is below face.min_presence.</summary>
    FaceTurnedAway,
    /// <summary>"gestures off".</summary>
    GesturesOff,
    /// <summary>A click with no snapped control and a pointer that was not still.</summary>
    NoTarget,
    /// <summary>Within the refractory time of the last gesture.</summary>
    Refractory,
    /// <summary>A hand gesture with the hand out of frame for part of the hold.</summary>
    NoHand,
    /// <summary>A thumbs up to a question about a risky control: only a spoken yes counts.</summary>
    RiskyQuestion,
    /// <summary>A yes or no with no question waiting.</summary>
    NoQuestion,
    /// <summary>The user cannot make it (calibration found no range), so it is off.</summary>
    NotCalibrated,
    /// <summary>The pointer is paused (the open mouth or "pointer off"): only the gesture that resumes it works.</summary>
    PointerPaused,
    /// <summary>Step 9: the user typed, clicked or moved the mouse by hand in the last face/hands.quiet_after_input_ms.</summary>
    UserInput,
}

/// <summary>vision.deixis choice kind: what "this" or "here" was taken to mean.</summary>
public enum DeixisChoice
{
    /// <summary>One control had at least deixis.min_share of the window.</summary>
    Control,
    /// <summary>"here" / "there": the median pointer position.</summary>
    Point,
    /// <summary>No control had enough of the window: the user is asked which.</summary>
    Ask,
    /// <summary>Nothing named under the pointer, or no pointer samples.</summary>
    None,
}

/// <summary>Where a pointer sample came from.</summary>
public enum PointerSource { Mouse, Head }

/// <summary>vision.session: one at start, one at end, one per change of setting.</summary>
public sealed record VisionSession : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.VisionSession;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required string Session { get; init; }
    public required VisionEvent Event { get; init; }
    public required string Time { get; init; }
    /// <summary>mouse, face or all.</summary>
    public required string Flag { get; init; }
    public required bool Record { get; init; }
    public required bool CameraOn { get; init; }
    public required bool GesturesOn { get; init; }
    public required bool PointerOn { get; init; }
    public required bool DwellOn { get; init; }
    /// <summary>The camera in use: name, sharing mode, size, frame rate; null when off or never opened.</summary>
    public required VisionCamera? Camera { get; init; }
    /// <summary>Each model's device ("face_landmarks": "NPU"); empty before any model loads.</summary>
    public required IReadOnlyDictionary<string, string> Devices { get; init; }
    /// <summary>The gesture: settings in force (numbers and names only).</summary>
    public required JsonObject Settings { get; init; }
    /// <summary>The audio clock (word times) minus the app clock, ms: 0 when they agree. Null when not measured.</summary>
    public required double? ClockOffsetMs { get; init; }
    /// <summary>A change: what changed it ("voice: camera_off", "hotkey", "idle"); null for start and end.</summary>
    public required string? Why { get; init; }
}

/// <summary>The camera a vision.session names.</summary>
/// <param name="Mode">shared or exclusive.</param>
public sealed record VisionCamera(string Name, string Mode, int Width, int Height, double Fps);

/// <summary>vision.stats: every gesture.stats_every_s while the lane runs.</summary>
public sealed record VisionStats : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.VisionStats;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required string Session { get; init; }
    /// <summary>Frames processed a second over the period (0 with the camera off).</summary>
    public required double Fps { get; init; }
    public required int Frames { get; init; }
    /// <summary>Frames the camera gave that were skipped (processing still busy, or stepped down).</summary>
    public required int Dropped { get; init; }
    /// <summary>Mean milliseconds per inference, by model.</summary>
    public required IReadOnlyDictionary<string, double> MsPerModel { get; init; }
    /// <summary>This process's CPU over the period, percent of one core times cores (0-100 of the machine).</summary>
    public required double CpuPercent { get; init; }
    /// <summary>Frame to cursor (frame time to SendInput), ms, p50 and p95; null without head pointer moves.</summary>
    public required double? FrameToCursorP50Ms { get; init; }
    public required double? FrameToCursorP95Ms { get; init; }
    /// <summary>Step 9's step-down level: 0 normal, 1 fewer frames while speaking, 2 blendshapes every other frame, 3 hands off.</summary>
    public required int StepDown { get; init; }
    /// <summary>Step 9: the head pointer's jitter at rest, px (median of the still seconds); null without a still second.</summary>
    public double? JitterPx { get; init; }
    /// <summary>Step 9: Parakeet's decode with the camera on minus without, ms (median of the last eight); null before one.</summary>
    public double? DecodeSlowdownMs { get; init; }
    /// <summary>Step 9: frames left out on purpose (step-down 1, while someone speaks).</summary>
    public int? Skipped { get; init; }
    /// <summary>Step 9: from the camera taking a frame to the frame reaching the lane, ms (the camera's and Windows' share of frame-to-cursor).</summary>
    public double? CameraDelayP50Ms { get; init; }
    public double? CameraDelayP95Ms { get; init; }
    /// <summary>
    /// 21 Dec 2026: the frame thread's time per frame (models, gestures, the live window), ms, p95 and the longest; and
    /// the longest wait between two frames it took. A gap far above 33 ms with short frames: the thread was starved.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FrameWorkP95Ms { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FrameWorkMaxMs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LongestGapMs { get; init; }
}

/// <summary>vision.gesture: a gesture held long enough, fired or suppressed.</summary>
public sealed record VisionGesture : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.VisionGesture;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required string Session { get; init; }
    /// <summary>The gesture's id in gestures.yaml (raise_eyebrows, pinch, dwell ...).</summary>
    public required string Gesture { get; init; }
    /// <summary>The highest score while held, as a fraction of the user's range (face) or the recognizer's score (hand).</summary>
    public required double Peak { get; init; }
    public required int HeldMs { get; init; }
    public required GestureOutcome Outcome { get; init; }
    /// <summary>Null when it fired.</summary>
    public required GestureSuppressed? Reason { get; init; }
    /// <summary>The action it stands for (click, right_click, stop ...).</summary>
    public required string Action { get; init; }
    /// <summary>The intent it made, when it fired and made one.</summary>
    public required int? IntentId { get; init; }
}

/// <summary>One control under the pointer during the deixis window.</summary>
/// <param name="Share">Its share of the window's samples, 0-1.</param>
public sealed record DeixisCandidate(string Name, string ControlType, double Share);

/// <summary>vision.deixis: how one "this" or "here" was resolved.</summary>
public sealed record VisionDeixis : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.VisionDeixis;
    public int V { get; init; } = ContractVersion.Current;
    public required long TMs { get; init; }
    public required string Session { get; init; }
    public required int UtteranceId { get; init; }
    /// <summary>The pointing word: this, that, it, here or there.</summary>
    public required string Word { get; init; }
    /// <summary>The word's start and end, app clock.</summary>
    public required long WordStartMs { get; init; }
    public required long WordEndMs { get; init; }
    /// <summary>The pointer samples' window, app clock: deixis.before_word_ms before the word to its end.</summary>
    public required long FromMs { get; init; }
    public required long ToMs { get; init; }
    public required int Samples { get; init; }
    /// <summary>Which pointer the samples came from (the one that moved last).</summary>
    public required PointerSource? PointerSource { get; init; }
    public required IReadOnlyList<DeixisCandidate> Candidates { get; init; }
    public required DeixisChoice Choice { get; init; }
    /// <summary>The control chosen, when the choice is control.</summary>
    public required string? ChoiceName { get; init; }
    /// <summary>[x, y], screen pixels: the median position for here and there, the control's centre otherwise.</summary>
    public required IReadOnlyList<int>? Point { get; init; }
    /// <summary>Why, as a code: majority, no_majority, nothing_named, no_samples, median.</summary>
    public required string Why { get; init; }

    /// <summary>The intent it made, when one was published.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? IntentId { get; init; }
}

/// <summary>
/// vision.frame (Step 8, --gesture-record only): one camera frame's numbers, as the gesture logic reads them, for
/// replay. Never an image, never landmarks (no face shape): presence, head angles, the 52 blendshape scores, the
/// hand's class and scores and pinch, whether someone was speaking, the switches, and the cursor. With
/// --gesture=mouse (no camera) one per pointer sample, face and hand null. Written to its own file,
/// demo/output/vision/&lt;session&gt;-stream.jsonl.
/// </summary>
public sealed record VisionFrame : IContractMessage
{
    public MessageType Type { get; init; } = MessageType.VisionFrame;
    public int V { get; init; } = ContractVersion.Current;
    /// <summary>The frame's capture time on the app clock.</summary>
    public required long TMs { get; init; }
    public required string Session { get; init; }
    /// <summary>Frames since the stream started, from 1.</summary>
    public required int Frame { get; init; }
    public required VisionFrameFace? Face { get; init; }
    public required VisionFrameHand? Hand { get; init; }
    /// <summary>Speech now or in the last face.quiet_after_speech_ms (face gestures wait).</summary>
    public required bool Speaking { get; init; }
    public required bool GesturesOn { get; init; }
    public required bool PointerOn { get; init; }
    /// <summary>Head or gesture calibration ran: the gesture machines were reset, not run.</summary>
    public required bool Calibrating { get; init; }
    /// <summary>Where the cursor was, physical pixels; null when it could not be read.</summary>
    public required IReadOnlyList<int>? Cursor { get; init; }
    /// <summary>The user's calibrated gesture ranges, id to [neutral, max]: on the first frame and when they change; null otherwise.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<double>>? Ranges { get; init; }
    /// <summary>--gesture=hands (21 Dec 2026): faces the face detector saw at its last check (face is null there: no face mesh runs).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FacesSeen { get; init; }
}

/// <summary>A frame's face: numbers only.</summary>
/// <param name="Blendshapes">The 52 scores in MediaPipe's order (empty without the blendshape model).</param>
public sealed record VisionFrameFace(double Presence, int Faces, double Yaw, double Pitch, double Roll, double Turned, IReadOnlyList<double> Blendshapes);

/// <summary>A frame's hand: numbers only.</summary>
/// <param name="Gesture">The classifier's best class, 0-7 in MediaPipe's order (None, Closed_Fist, Open_Palm, Pointing_Up, Thumb_Down, Thumb_Up, Victory, ILoveYou).</param>
public sealed record VisionFrameHand(double Presence, double Right, int Gesture, double Score, IReadOnlyList<double> Scores, double Pinch)
{
    /// <summary>
    /// 21 Dec 2026: for index, middle, ring and little finger, the tip's distance from the wrist over the middle
    /// joint's (straight about 1.35, bent under 1.1): which fingers are up. Not a shape: four numbers.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<double>? Fingers { get; init; }

    /// <summary>21 Dec 2026: the palm's centre in the image and its size (wrist to middle finger base), pixels: [x, y, size].</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<double>? Palm { get; init; }

    /// <summary>
    /// 21 Dec 2026: which way the index and middle finger point, in degrees: 0 up, 90 to the user's right, 180 down
    /// (as for a camera that does not mirror). Two-finger scroll goes by it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Angle { get; init; }

    /// <summary>21 Dec 2026: which way the index finger alone points, degrees as <see cref="Angle"/> (one-finger scroll goes by it).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? IndexAngle { get; init; }

    /// <summary>
    /// 21 Dec 2026: the thumb, [out, angle]: its tip's distance from the middle finger's base over the palm's length
    /// (tucked about 0.3-0.6, out about 1.1), and which way it points in degrees as <see cref="Angle"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<double>? Thumb { get; init; }
}
