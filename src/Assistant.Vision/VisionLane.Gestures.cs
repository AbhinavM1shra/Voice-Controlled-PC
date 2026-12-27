using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Step 5: face gestures. Each frame after the head pointer: arming (gestures on, one face, facing the camera,
/// nobody speaking), the state machines, and what fired: clicks and scrolls are intents on Block 8 (through the
/// voice session, so Blocks 9 and 10 handle them like speech), listen is set_mode listening plus one utterance of
/// microphone, toggle_pointer pauses or resumes the head pointer here. Every suppression is a vision.gesture line.
/// "calibrate" goes on from the head to the gestures, twice each.
/// </summary>
public sealed partial class VisionLane
{
    private long _faceSeenTMs = long.MinValue / 4;

    private FaceGestures? _faces;
    private DoubleBlink? _blink;
    private GestureCalibration? _gestureCalibration;
    private FaceAttention? _attention;
    private volatile bool _speaking;
    private long _speechEndedMs = long.MinValue / 4;
    private string? _lastFired;

    /// <summary>Whether the talk key is held now (set by Assistant.Voice): that counts as speaking.</summary>
    public Func<bool>? TalkKeyHeld { get; set; }

    /// <summary>Opens the microphone for one utterance (set by Assistant.Voice); false when it was open already.</summary>
    public Func<bool>? ListenOnce { get; set; }

    /// <summary>The face gestures (null without the camera, or when gestures.yaml has none).</summary>
    public FaceGestures? Faces => _faces;

    /// <summary>Speech started (Blocks 1-4): face gestures wait until it ends and face.quiet_after_speech_ms more.</summary>
    public void SpeechStarted()
    {
        _speaking = true;
        if (PointsOnly) _live?.Changed();
    }

    public void SpeechEnded()
    {
        _speaking = false;
        Volatile.Write(ref _speechEndedMs, _clock.NowMs);
    }

    private bool Speaking(long nowMs) =>
        _speaking || (TalkKeyHeld?.Invoke() ?? false) || nowMs - Volatile.Read(ref _speechEndedMs) < _config.Face.QuietAfterSpeechMs;

    private void StartFaceGestures()
    {
        if (_engine is null || !Flag.Head) return;
        _blink = _config.Face.DoubleBlink.Enabled && _choices.Allows(Gestures.BlinkTwice) ? new DoubleBlink(_config.Face.DoubleBlink, _config.Face) : null;
        try
        {
            var gestures = FaceGestureSet.Load(_config.Face, Path.Combine(_root, "data", "gestures.yaml") is var p && File.Exists(p) ? p : null);
            // One that is off is not looked for at all, so it can't keep another one waiting either.
            gestures = [.. gestures.Where(g => _choices.Allows(Gestures.Of(g)))];
            _attention = new FaceAttention(_config.Face);
            _faces = gestures.Count == 0 ? null : new FaceGestures(gestures, _config.Face, _config.Calibration) { Ranges = _head?.Profile?.Gestures };
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            _say($"Face gestures are off: {e.Message}", true);
        }
    }

    /// <summary>
    /// Each frame after the head pointer (the frame thread): speech, the switches and calibration read once, the frame
    /// recorded (--gesture-record), then the face gestures and the hand gestures. Replay (Step 8) runs the same.
    /// </summary>
    private void OnGestureFrame(FrameResult result)
    {
        // An intent that never got a result frees the cursor after 5 s, not at the next intent (21 Dec 2026).
        Freeze();
        FaceSeen(result);
        PeopleSeen(result);
        // Step 9: the user's own keyboard and mouse (gestures give way to them).
        foreach (var key in _input.Poll(_clock.NowMs, _head?.CursorAt, acting: !_acting.IsEmpty, holdingButton: _hands?.Dragging == true))
            _say($"Key 0x{key:X2} seems stuck; ignoring it.", false);
        var speaking = Speaking(_clock.NowMs);
        var gesturesOn = State.GesturesOn;
        // Switched off while they were measured: then nobody goes on with it, and the hands would wait for its end for ever (found on 24 Dec 2026).
        if (_gestureCalibration is not null && _faces is null) StopMeasuring("the face gestures were turned off");
        var calibrating = _gestureCalibration is not null || _head?.Calibrating == true;
        Record(result, speaking, gesturesOn, calibrating);
        if (_head is { } head && (_faces is not null || _blink is not null || _switchedOff is not null && _choices.Face)) OnFaceFrame(result, _faces, head, speaking, gesturesOn);
        if (_hands is { } hands && !calibrating && _choices.Hands)
        {
            // A face in view (with --gesture=hands, the face detector's last check): someone is at the PC, facing it.
            // With --gesture=hands a face seen in the last hands.face_grace_ms counts: the raised hand often hides it.
            if (result.FacePresent) _faceSeenTMs = result.FrameTMs;
            var face = result.FacePresent || !_config.Hands.NeedFace || result.FrameTMs - _faceSeenTMs <= _config.Hands.FaceGraceMs;
            var whyNot = HandGestures.WhyNot(gesturesOn, face, _config.Hands, _input.Since(_clock.NowMs));
            var handEvents = hands.Update(OfThoseOn(result.Hand), whyNot, result.FrameTMs);
            Thumbs(result.Hand, hands.Label, whyNot, result.FrameTMs);
            foreach (var e in handEvents)
            {
                // The thumb pointing sideways is back or forward, and the "call me" sign paste, not a thumbs up or down (yes, no).
                if (e.Action is HandAction.Yes or HandAction.No && _touchpad?.ThumbSideways == true) continue;
                if (e.Action is HandAction.Yes or HandAction.No && !ThumbAnswers(e)) continue;
                HandleHand(e);
            }
            // --gesture=hands: the touchpad gestures, and what the camera sees, on the console when it changes.
            if (_touchpad is { } pad)
            {
                pad.OneFingerRests = _resting.Update(result.Hand, result.Face, result.FrameTMs);
                foreach (var e in pad.Update(result.Hand, whyNot, result.FrameTMs))
                {
                    if (_choices.Allows(Gestures.Of(e.Action))) HandleTouchpad(e);
                    else if (e.Outcome == GestureOutcome.Fired) IsOff(_switchedOff?.Made(Gestures.Of(e.Action), _choices));
                }
            }
            IsOff(_switchedOff?.Hand(result.Hand, _config.Hands, _choices, whyNot is null, result.FrameTMs));
            if (_seen?.Update(result.Hand, result.FrameTMs, _touchpad?.Seen ?? FingerPose.None) is { } seen && Mentioned(seen, result.Hand) is { } line) _say(line, false);
            ShowLive(result.Hand, whyNot);
        }
        TellMeasure(result);
    }

    /// <summary>Only for the app, where the user can switch a gesture off and forget about it. In the console all are on.</summary>
    private SwitchedOff? _switchedOff;

    /// <summary>A gesture that is switched off was shown: it does nothing, and the user hears why. Once for each.</summary>
    private void IsOff(string? gesture)
    {
        if (gesture is null) return;
        _log.Write(Session(VisionEvent.Change, $"{gesture} was shown, and is off"));
        News?.Invoke(new LaneNews(LaneNewsKind.GestureIsOff) { Gesture = gesture });
    }

    private long _twoSinceTMs = -1, _oneSinceTMs = -1;

    /// <summary>More than one face for a third of a second, or one again for as long: a face at the door for one picture is no news.</summary>
    private void PeopleSeen(FrameResult result)
    {
        var two = _faces is not null && result.Face is { Faces: > 1 };
        if (two == _twoPeople)
        {
            (_twoSinceTMs, _oneSinceTMs) = (-1, -1);
            return;
        }
        ref var since = ref two ? ref _twoSinceTMs : ref _oneSinceTMs;
        if (since < 0) since = result.FrameTMs;
        if (result.FrameTMs - since < 350) return;
        _twoPeople = two;
        LookAgain();
    }

    /// <summary>A thumb up or down that is turned off is a hand in no pose.</summary>
    private HandObservation? OfThoseOn(HandObservation? hand) =>
        hand is not null && Gestures.Of(hand.Gesture) is { } gesture && !_choices.Allows(gesture) ? hand with { Gesture = "None", GestureScore = 0 } : hand;

    /// <summary>What the camera sees of the hand, as the console says it. The app only says what the hand can do now, without numbers.</summary>
    private string? Mentioned(string seen, HandObservation? hand)
    {
        if (Flag.Choices is null) return $"Hand: {seen}";
        // It says what a gesture did, and has no room for what one could do.
        if (Colors is not null) return null;
        var gesture = Gestures.Of(_touchpad?.Seen ?? FingerPose.None) ?? (hand is null || hand.GestureScore < _config.Hands.MinScore ? null : Gestures.Of(hand.Gesture));
        if (gesture is null || !_choices.Allows(gesture)) return null;
        var number = seen.IndexOf(" (0.", StringComparison.Ordinal);
        var words = number < 0 ? seen : seen[..number];
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>--gesture-window: what the gestures make of this frame's hand.</summary>
    private void ShowLive(HandObservation? hand, GestureSuppressed? whyNot)
    {
        if (_window is not { } window) return;
        var pose = _touchpad?.Seen ?? FingerPose.None;
        var pad = _touchpad;
        var zone = pad?.Zone ?? PointZone.None;
        var heldFor = pad is null ? "" : string.Create(CultureInfo.InvariantCulture, $" {pad.ZoneHeldMs / 1000.0:0.0} s");
        var angle = pad?.Angle is { } a ? string.Create(CultureInfo.InvariantCulture, $" ({a:0}°)") : "";
        var seen = pad?.Zooming == true ? "Thumb and index (L): zooming: open them to zoom in, close to zoom out" : pose switch
        {
            FingerPose.One or FingerPose.Two => $"{(pose == FingerPose.One ? "One finger" : "Two fingers")} pointing {Way(zone)}{angle}" + zone switch
            {
                PointZone.Up when pad!.ScrollZone > 0 => ": scrolling up",
                PointZone.Down when pad!.ScrollZone < 0 => ": scrolling down",
                PointZone.Up when pose == FingerPose.Two => string.Create(CultureInfo.InvariantCulture, $": the top of the page at {_config.Hands.PageHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                PointZone.Down when pose == FingerPose.Two => string.Create(CultureInfo.InvariantCulture, $": the end of the page at {_config.Hands.PageHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                PointZone.Right when pose == FingerPose.Two => string.Create(CultureInfo.InvariantCulture, $": next tab at {_config.Hands.TabHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                PointZone.Left when pose == FingerPose.Two => string.Create(CultureInfo.InvariantCulture, $": tab before at {_config.Hands.TabHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                _ => "",
            },
            FingerPose.Three => "Three fingers" + (pad?.Resting == true ? ": resting, now swipe right or left (app)" : ""),
            FingerPose.Four => $"Four fingers pointing {Way(zone)}{angle}" + zone switch
            {
                PointZone.Up => string.Create(CultureInfo.InvariantCulture, $": Task View at {_config.Hands.FourHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                PointZone.Down => string.Create(CultureInfo.InvariantCulture, $": the desktop at {_config.Hands.FourHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                _ => "",
            },
            FingerPose.Thumb => $"Thumb pointing {Way(zone)}{angle}" + zone switch
            {
                PointZone.Left => string.Create(CultureInfo.InvariantCulture, $": back at {_config.Hands.ThumbHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                PointZone.Right => string.Create(CultureInfo.InvariantCulture, $": forward at {_config.Hands.ThumbHoldMs / 1000.0:0.0} s ({heldFor.Trim()})"),
                _ => _thumbs?.Use switch
                {
                    ThumbUse.Answer => ": answers the question",
                    ThumbUse.Volume when _config.Hands.Volume => ": volume",
                    ThumbUse.Ignored => ": lower it and show it again",
                    _ => "",
                },
            },
            FingerPose.Rock => string.Create(CultureInfo.InvariantCulture, $"Rock sign: copy at {_config.Hands.CopyHoldMs / 1000.0:0.0} s"),
            FingerPose.Call => string.Create(CultureInfo.InvariantCulture, $"\"Call me\" sign: paste at {_config.Hands.PasteHoldMs / 1000.0:0.0} s"),
            _ => HandSeen.Describe(hand, _config.Hands.MinScore) is var d ? char.ToUpperInvariant(d[0]) + d[1..] : "",
        };
        if (Gestures.Of(pose) is { } gesture && !_choices.Allows(gesture)) seen = $"{char.ToUpperInvariant(HandSeen.Describe(hand, _config.Hands.MinScore)[0])}{HandSeen.Describe(hand, _config.Hands.MinScore)[1..]}: turned off";
        var heldBack = whyNot switch
        {
            null => null,
            GestureSuppressed.GesturesOff => "gestures are off (say \"gestures on\")",
            // On screen only: it names keys, so it never goes to a log, the stream or the console.
            GestureSuppressed.UserInput => _input.Why(_clock.NowMs, _config.Hands.QuietAfterInputMs) ?? "you used the keyboard or mouse just now",
            GestureSuppressed.NoFace => "no face in view",
            var other => other.ToString(),
        };
        var ratios = hand is null ? null : Fingers.Ratios(hand.World);
        var (last, lastAt) = _liveLast;
        window.PushInfo(hand, new LiveInfo(seen, pad?.Engaged is FingerPose.One or FingerPose.Two or FingerPose.Three or FingerPose.Four or FingerPose.Thumb or FingerPose.Rock or FingerPose.Call, ratios,
            _config.Hands.FingerUpRatio, heldBack, last, lastAt));
    }

    private static string Way(PointZone zone) => zone switch
    {
        PointZone.Up => "up",
        PointZone.Down => "down",
        PointZone.Right => "right",
        PointZone.Left => "left",
        _ => "at an angle",
    };

    /// <summary>
    /// The head's calibration ended: go on to the gestures unless no face was seen. A head that did not calibrate
    /// (too little movement) still gets its gestures calibrated: joystick mode needs no range.
    /// </summary>
    private void HeadCalibrated(string line, bool warning, bool faceSeen, bool calibrated)
    {
        // How far the head turned, in degrees: a range that is too small makes the pointer jump, and nothing said so (27 Dec 2026).
        _log.Write(Session(VisionEvent.Change, !calibrated ? $"calibration failed: {(faceSeen ? "the head turned too little" : "no face")}" : _head?.Profile is not { } p ? "calibrated"
            : string.Create(CultureInfo.InvariantCulture, $"calibrated: {Math.Abs(p.LeftYaw - p.NeutralYaw):0} left, {Math.Abs(p.RightYaw - p.NeutralYaw):0} right, {Math.Abs(p.UpPitch - p.NeutralPitch):0} up, {Math.Abs(p.DownPitch - p.NeutralPitch):0} down")));
        if (MeasureEnded(calibrated ? MeasureProblem.None : faceSeen ? MeasureProblem.TooSmall : MeasureProblem.NoFace)) return;
        if (!faceSeen || _faces is null)
        {
            _say(line, warning);
            return;
        }
        var next = $"Now the face gestures, {_config.Calibration.GestureRepeats} times each: do what the middle of the screen says.";
        _say(calibrated ? $"{line} {next}" : $"{line.Replace(" Say \"calibrate\" to try again.", "", StringComparison.Ordinal)} {next} Afterwards, say \"calibrate\" to try the head again.", warning);
        CalibrateGestures();
    }

    private void StopMeasuring(string why)
    {
        _gestureCalibration = null;
        _head?.ShowPrompt(null, 0);
        _log.Write(Session(VisionEvent.Change, $"gesture calibration stopped: {why}"));
        MeasureEnded(MeasureProblem.NotThere);
    }

    private void CalibrateGestures()
    {
        if (_faces is null) return;
        _gestureCalibration = new GestureCalibration(_faces.Gestures, _config.Calibration, _clock.NowMs);
        _faces.Reset();
        _say(_gestureCalibration.Prompt, false);
        _head?.ShowPrompt(_gestureCalibration.Prompt, 0);
    }

    /// <summary>One frame's face: calibration's step, or the gesture machines (reset while anything calibrates).</summary>
    private void OnFaceFrame(FrameResult result, FaceGestures? faces, HeadPointerDriver head, bool speaking, bool gesturesOn)
    {
        if (_gestureCalibration is { } calibration)
        {
            faces?.Reset();
            _blink?.Reset();
            _switchedOff?.Reset();
            if (calibration.Add(result.Face, result.DoneTMs)) GestureCalibrationStep(calibration);
            if (!_guided) head.ShowPrompt(calibration.Done ? null : calibration.Prompt, calibration.Progress);
            return;
        }
        if (head.Calibrating)
        {
            faces?.Reset();
            _blink?.Reset();
            _switchedOff?.Reset();
            return;
        }
        _attention ??= new FaceAttention(_config.Face);
        _attention.Add(result.Face, head.Profile is { } rest ? (rest.NeutralYaw, rest.NeutralPitch) : null, result.FrameTMs);
        // Any voice is heard, also of other people: with the talk key, or a mouth that moves, it is the user's own.
        var held = TalkKeyHeld?.Invoke() ?? false;
        var sinceInput = _input.Since(_clock.NowMs);
        GestureSuppressed? WhyNotSince(long began) => FaceGestures.WhyNot(result.Face, _config.Face, gesturesOn, held || speaking && _attention.Spoke(began), sinceInput, _attention.Away(began));
        var whyNot = WhyNotSince(result.FrameTMs);
        if (faces is not null)
        {
            foreach (var e in faces.Update(result.Face, WhyNotSince, result.FrameTMs))
            {
                Handle(e, head, result.Face);
            }
        }
        // 21 Dec 2026: two quick blinks click, as raised eyebrows do.
        if (_blink?.Update(result.Face, whyNot, result.FrameTMs) is { } blink) Handle(blink, head, result.Face);
        IsOff(_switchedOff?.Face(result.Face, whyNot, _choices, result.FrameTMs));
    }

    private void GestureCalibrationStep(GestureCalibration calibration)
    {
        if (!calibration.Done)
        {
            if (!_guided) _say(calibration.Prompt, false);
            return;
        }
        _gestureCalibration = null;
        _head?.ShowPrompt(null, 0);
        if (calibration.Failed is { } failed)
        {
            _log.Write(Session(VisionEvent.Change, "gesture calibration failed"));
            if (MeasureEnded(MeasureProblem.NoFace)) return;
            _say($"Gesture calibration stopped: {failed}. Say \"calibrate\" to try again.", true);
            return;
        }
        if (_faces is not { } faces1) return; // turned off meanwhile
        // Those that are turned off were not asked for, and keep what they had.
        var asked = calibration.Gestures.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var ranges = new Dictionary<string, GestureRange>(calibration.Ranges, StringComparer.Ordinal);
        foreach (var (id, range) in _head?.Profile?.Gestures ?? new Dictionary<string, GestureRange>())
        {
            if (!asked.Contains(id)) ranges[id] = range;
        }
        faces1.Ranges = ranges;
        var skipped = calibration.Skipped.Count == 0 ? "" : $" Too small to use, so left out: {string.Join(", ", calibration.Skipped.Select(id => id.Replace('_', ' ')))}.";
        try
        {
            if (_head is { } head) head.SaveProfile((head.Profile ?? HeadProfile.Default(_config.Calibration)) with { Gestures = ranges });
            if (!_guided) _say("Face gestures calibrated." + skipped, calibration.Skipped.Count > 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            _say($"Face gestures calibrated for now; the profile was not saved ({e.Message})." + skipped, true);
        }
        _log.Write(Session(VisionEvent.Change, "gestures calibrated" + (calibration.Skipped.Count > 0 ? $", too small: {string.Join(", ", calibration.Skipped)}" : "")));
        MeasureEnded(calibration.Skipped.Count > 0 ? MeasureProblem.TooSmall : MeasureProblem.None);
    }

    private readonly Dictionary<GestureSuppressed, long> _toldHeld = [];

    /// <summary>
    /// Something held a gesture back that clicks: the user hears why (27 Dec 2026: six tries, and not a word). Not each time, because people raise their
    /// eyebrows also when they talk, and not while the face is so far away that it is not meant for the PC.
    /// </summary>
    private void SayWhyHeld(FaceGestureDef gesture, GestureSuppressed why, FaceObservation? face)
    {
        if (!gesture.Clicks && why != GestureSuppressed.NotCalibrated || face is { } seen && seen.Pose.Turned >= _config.Face.MaxTurnCameraDeg) return;
        // These the bar shows already, or there is nothing that the user could do.
        if (why is GestureSuppressed.GesturesOff or GestureSuppressed.NoFace or GestureSuppressed.TwoFaces or GestureSuppressed.Refractory) return;
        var now = _clock.NowMs;
        if (_toldHeld.TryGetValue(why, out var last) && now - last < (why == GestureSuppressed.Speaking ? 30_000 : 6_000)) return;
        _toldHeld[why] = now;
        News?.Invoke(new LaneNews(LaneNewsKind.GestureHeld) { Gesture = gesture.Id, HeldBy = why });
    }

    private void Handle(FaceGestureEvent e, HeadPointerDriver head, FaceObservation? face)
    {
        var g = e.Gesture;
        var action = FaceGestureDef.Wire(g.Action);
        if (e.Outcome == GestureOutcome.Suppressed)
        {
            LogGesture(e, action, null, e.Reason, face);
            if (e.Reason is { } why) SayWhyHeld(g, why, face);
            return;
        }
        if (IsOnlyShown(action))
        {
            LogGesture(e, action, null, null);
            return;
        }
        var now = _clock.NowMs;
        if (g.Action == FaceAction.TogglePointer)
        {
            if (!_choices.Head) return;
            VisionReply reply;
            lock (_gate) reply = State.TogglePointer();
            LookAgain();
            head.PointerOn = State.PointerOn;
            if (State.PointerOn) head.Recenter();
            head.ShowLabel(State.PointerOn ? "Pointer on" : "Pointer paused");
            Tell(g.Id, State.PointerOn ? "pointer_on" : "pointer_paused");
            _log.Write(Session(VisionEvent.Change, $"gesture: {g.Id}"));
            _say(reply.Say, false);
            LogGesture(e, action, null, null);
            return;
        }
        // Without pointing by head the mouse is the pointer, and it is still: a moving one holds gestures back (UserInput).
        var mouse = _choices.Head ? null : Cursor.Position();
        var target = mouse is { } on1 ? _live?.At(on1.X, on1.Y) : State.PointerOn ? head.Target : null;
        if (_choices.Head && g.Clicks && GestureIntents.ClickBlocked(target, head.StillMs(now), State.PointerOn, _config.Face) is { } blocked)
        {
            LogGesture(e with { Outcome = GestureOutcome.Suppressed }, action, null, blocked, face);
            SayWhyHeld(g, blocked, face);
            return;
        }
        var pointer = (State.PointerOn ? head.Point : null) ?? Cursor.Position() ?? (0, 0);
        if (GestureIntents.ForFace(e, pointer, target, _config.Face.ScrollNotches, now) is not { } intent || Publish is not { } publish)
        {
            LogGesture(e, action, null, null);
            return;
        }
        head.ShowLabel(g.Label);
        _lastFired = $"{g.Id} ({g.Label.ToLowerInvariant()})";
        var on = target is null ? $"at {pointer.X},{pointer.Y}" : $"on {ControlKinds.Describe(target)}";
        _ = PublishGestureAsync(e, action, intent, g.Action == FaceAction.Listen ? $"{g.Id}: listening" : $"{g.Id}: {g.Label.ToLowerInvariant()} {on}", publish);
    }

    private async Task PublishGestureAsync(FaceGestureEvent e, string action, Intent intent, string line, Func<Intent, string, Task<ActionResult?>> publish)
    {
        ActionResult? result = null;
        try
        {
            result = await AnswerOf(publish(intent, line)).ConfigureAwait(false);
            if (e.Gesture.Action == FaceAction.Listen)
            {
                if (result?.Status == ActionStatus.Done && ListenOnce?.Invoke() == true)
                {
                    _say("Listening for one sentence.", false);
                    Tell(e.Gesture.Id, action);
                }
            }
            else if (result?.Status == ActionStatus.Done) Tell(e.Gesture.Id, action);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            _say($"The {e.Gesture.Id.Replace('_', ' ')} gesture did not go through: {x.Message}", true);
        }
        LogGesture(e, action, result?.IntentId, null);
    }

    /// <param name="face">For one that was held back: how the head was turned goes into the log, because the reason alone doesn't say by how much it missed.</param>
    private void LogGesture(FaceGestureEvent e, string action, int? intentId, GestureSuppressed? reason, FaceObservation? face = null) =>
        _log.Write(new VisionGesture
        {
            TMs = _clock.NowMs,
            Session = _log.Session,
            Gesture = e.Gesture.Id,
            Peak = e.Peak,
            HeldMs = e.HeldMs,
            Outcome = reason is null ? GestureOutcome.Fired : GestureOutcome.Suppressed,
            Reason = reason,
            Action = action,
            IntentId = intentId,
        }, reason is null || face is null ? null : new System.Text.Json.Nodes.JsonObject
        {
            ["head"] = new System.Text.Json.Nodes.JsonObject
            {
                ["turned"] = Math.Round(face.Pose.Turned), ["yaw"] = Math.Round(face.Pose.Yaw), ["pitch"] = Math.Round(face.Pose.Pitch),
                ["rest_yaw"] = _head?.Profile is { } rest ? Math.Round(rest.NeutralYaw) : null, ["rest_pitch"] = _head?.Profile is { } at ? Math.Round(at.NeutralPitch) : null,
            },
        });

    /// <summary>The console's face gesture line: on or off, ranges, the values now, the last fired.</summary>
    private string? FaceStatusLine()
    {
        var blink = _blink is { } b ? string.Create(CultureInfo.InvariantCulture, $"; eyes {b.Value:0.00} (at rest {b.Rest:0.00}; blink twice to click)") : "";
        if (_faces is not { } faces) return blink.Length > 0 ? $"  Face gestures: {(State.GesturesOn ? "on" : "off")}{blink}." : null;
        var ranges = faces.Ranges is { Count: > 0 } r
            ? "calibrated" + (faces.Gestures.Where(g => r.TryGetValue(g.Id, out var range) && !g.Usable(range, _config.Calibration.MinGestureRange)).Select(g => g.Id).ToList() is { Count: > 0 } left
                ? $" ({string.Join(", ", left)} left out)" : "")
            : "default ranges (say \"calibrate\")";
        var values = string.Join(", ", faces.Gestures.Select((g, i) => string.Create(CultureInfo.InvariantCulture, $"{g.Id} {Math.Max(0, faces.Values[i]):0.00}")));
        return $"  Face gestures: {(State.GesturesOn ? "on" : "off")}, {ranges}; now {values}{blink}" + (_lastFired is { } last ? $"; last fired: {last}." : ".");
    }
}
