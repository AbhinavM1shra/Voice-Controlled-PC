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
