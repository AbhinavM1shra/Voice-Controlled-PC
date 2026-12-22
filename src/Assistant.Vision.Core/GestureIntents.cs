using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// The intents a gesture or a dwell makes (Steps 4-6): source vision.gesture, kind command, args.gesture naming what
/// made it. utterance_id and snapshot_id are placeholders (1): the voice session fills in the last utterance and a
/// fresh snapshot, and the target's app, when it publishes them on Block 8. intent_id 0: Block 8 numbers it.
/// </summary>
public static class GestureIntents
{
    /// <summary>A click at a point (left or right, one or two clicks), on the control there when there is one.</summary>
    public static Intent Click(string gesture, (int X, int Y) at, ControlRef? on, string button, int clicks, double confidence, long startMs, long nowMs) =>
        Make(gesture, IntentAction.ClickPoint, on, confidence, startMs, nowMs, new JsonObject
        {
            ["x"] = at.X,
            ["y"] = at.Y,
            ["button"] = button,
            ["clicks"] = clicks,
        });

    /// <summary>
    /// A face gesture's intent (Step 5): clicks at the snapped control's centre or the pointer, scrolls at the
    /// pointer, listen is set_mode listening (the voice side then opens the microphone for one utterance);
    /// toggle_pointer has none (the lane pauses or resumes the pointer itself).
    /// </summary>
    public static Intent? ForFace(FaceGestureEvent fired, (int X, int Y) pointer, ControlRef? target, int scrollNotches, long nowMs)
    {
        var g = fired.Gesture;
        var start = nowMs - fired.HeldMs;
        var at = target?.Centre ?? pointer;
        return g.Action switch
        {
            FaceAction.Click => Click(g.Id, at, target, "left", 1, fired.Confidence, start, nowMs),
            FaceAction.RightClick => Click(g.Id, at, target, "right", 1, fired.Confidence, start, nowMs),
            FaceAction.DoubleClick => Click(g.Id, at, target, "left", 2, fired.Confidence, start, nowMs),
            FaceAction.ScrollDown or FaceAction.ScrollUp => Make(g.Id, IntentAction.ScrollPoint, target, fired.Confidence, start, nowMs, new JsonObject
            {
                ["x"] = pointer.X,
                ["y"] = pointer.Y,
                ["direction"] = g.Action == FaceAction.ScrollDown ? "down" : "up",
                ["amount"] = scrollNotches,
            }),
            FaceAction.Listen => Make(g.Id, IntentAction.SetMode, null, fired.Confidence, start, nowMs, new JsonObject { ["mode"] = "listening" }),
            _ => null,
        };
    }

    /// <summary>
    /// A hand gesture's intent (Step 6): open palm is stop; a short pinch a click at the snapped control or the
    /// pointer; a long pinch the left button down there (pointer_down) and, when it opens, up at the pointer
    /// (pointer_up). Thumbs make none: they answer Block 9's question as the bar's Yes and No do.
    /// </summary>
    public static Intent? ForHand(HandGestureEvent fired, (int X, int Y) pointer, ControlRef? target, long nowMs)
    {
        var start = nowMs - fired.HeldMs;
        var at = target?.Centre ?? pointer;
        return fired.Action switch
        {
            HandAction.Stop => Make(fired.Gesture, IntentAction.Stop, null, fired.Confidence, start, nowMs, []),
            HandAction.Click => Click(fired.Gesture, at, target, "left", 1, fired.Confidence, start, nowMs),
            HandAction.DragStart => Make(fired.Gesture, IntentAction.PointerDown, target, fired.Confidence, start, nowMs,
                new JsonObject { ["x"] = at.X, ["y"] = at.Y, ["button"] = "left" }),
            HandAction.DragEnd => Make(fired.Gesture, IntentAction.PointerUp, target, fired.Confidence, start, nowMs,
                new JsonObject { ["x"] = pointer.X, ["y"] = pointer.Y, ["button"] = "left" }),
            _ => null,
        };
    }

    /// <summary>
    /// A touchpad gesture's intent (--gesture=hands, 21 Dec 2026): two-finger scroll is the wheel at the mouse pointer;
    /// a three-finger swipe presses its keys (Alt+Tab, Alt+Shift+Tab, Win+Tab, Win+D; none is a risky chord).
    /// </summary>
    public static Intent ForTouchpad(TouchpadEvent fired, (int X, int Y) pointer, long nowMs)
    {
        var start = nowMs - fired.HeldMs;
        // The pinch zoom: Ctrl+wheel at the pointer (args.modifier ctrl), a notch, up: in.
        if (fired.Action is TouchpadAction.ZoomIn or TouchpadAction.ZoomOut)
            return Make(fired.Gesture, IntentAction.ScrollPoint, null, 0.95, start, nowMs, new JsonObject
            {
                ["x"] = pointer.X,
                ["y"] = pointer.Y,
                ["direction"] = fired.Action == TouchpadAction.ZoomOut ? "down" : "up",
                ["amount"] = fired.Amount,
                ["modifier"] = "ctrl",
            });
        if (fired.Action is TouchpadAction.ScrollUp or TouchpadAction.ScrollDown)
            return Make(fired.Gesture, IntentAction.ScrollPoint, null, 0.95, start, nowMs, new JsonObject
            {
                ["x"] = pointer.X,
                ["y"] = pointer.Y,
                ["direction"] = fired.Action == TouchpadAction.ScrollDown ? "down" : "up",
                ["amount"] = fired.Amount,
            });
        // The volume and mute: set directly and read back, not by keys (Windows refuses keys while an administrator's window is in front).
        if (fired.Action is TouchpadAction.VolumeUp or TouchpadAction.VolumeDown)
            return Make(fired.Gesture, IntentAction.SystemSet, null, 0.95, start, nowMs, new JsonObject
            {
                ["property"] = "volume",
                ["change"] = $"{(fired.Action == TouchpadAction.VolumeUp ? '+' : '-')}{fired.Amount}",
            });
        if (fired.Action == TouchpadAction.Mute)
            return Make(fired.Gesture, IntentAction.SystemSet, null, 0.95, start, nowMs, new JsonObject { ["property"] = "mute", ["change"] = "toggle" });
        return Make(fired.Gesture, IntentAction.PressKeys, null, 0.95, start, nowMs, new JsonObject
        {
            ["keys"] = new JsonArray([.. TouchpadEvent.Keys(fired.Action).Select(k => (JsonNode)k)]),
        });
    }

    /// <summary>
    /// Why a face click may not go (null: it may): the pointer paused, or no snapped control and a pointer that
    /// was not still for face.click_still_ms.
    /// </summary>
    public static GestureSuppressed? ClickBlocked(ControlRef? target, long stillMs, bool pointerOn, FaceConfig config) =>
        !pointerOn ? GestureSuppressed.PointerPaused
        : target is null && stillMs < config.ClickStillMs ? GestureSuppressed.NoTarget
        : (GestureSuppressed?)null;

    public static Intent Make(string gesture, IntentAction action, ControlRef? on, double confidence, long startMs, long nowMs, JsonObject args)
    {
        args["gesture"] = gesture;
        return new Intent
        {
            TMs = nowMs,
            IntentId = 0,
            UtteranceId = 1,
            SnapshotId = 1,
            Source = IntentSource.VisionGesture,
            Kind = IntentKind.Command,
            Action = action,
            Target = on is null ? null : new IntentTarget(null, on.Name, on.ControlType, ""),
            Args = args,
            Confidence = Math.Round(Math.Clamp(confidence, 0, 1), 3),
            TStartMs = Math.Min(startMs, nowMs),
            TEndMs = nowMs,
        };
    }
}
