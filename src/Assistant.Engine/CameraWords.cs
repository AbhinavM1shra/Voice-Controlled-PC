using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice;

/// <summary>Which words are meant for the camera and the pointer ("camera off", "stop pointing"). They never reach Part 2 or the language model.</summary>
internal static class CameraWords
{
    /// <param name="IsNear">It was not said in exactly these words: "pointer of".</param>
    /// <param name="IsOff">What it would turn off is off already, so nothing is done. Most likely it was to be turned on, and nothing is turned on by a guess.</param>
    internal sealed record Heard(VisionCommand Command, bool IsNear, bool IsOff = false);

    /// <summary>
    /// The camera's command that these words are, said alone. Words that are only nearly right count when they turn something off, and no command is called that.
    /// Not while it is paused: then the room may say them, and nobody means us.
    /// </summary>
    /// <param name="isOn">What the command would turn off is on now; null: there is neither camera nor pointer.</param>
    /// <param name="isCommand">One of Part 2's commands matches the words. Asked last.</param>
    internal static Heard? Of(string text, VisionPhrases? phrases, Func<VisionCommand, bool>? isOn, Mode? mode, Func<bool> isCommand)
    {
        if (phrases is null) return null;
        if (phrases.Match(text) is { } exact) return new(exact, false);
        return isOn is not null && mode != Mode.Sleep && phrases.MatchNear(text) is { } near && !isCommand() ? new(near, true, !isOn(near)) : null;
    }

    /// <summary>What to do with words that the speech model was so sure of.</summary>
    internal enum Then
    {
        DoIt,
        Ask,

        /// <summary>It can have been anything: a door, or somebody else.</summary>
        Nothing,
    }

    /// <summary>
    /// 27 Dec 2026: "camera of", heard at 0.36, turned the camera off, and for six minutes neither the head nor a hand did anything. Without the camera nothing
    /// is left that could bring it back but the voice, so it needs surer words than the pointer, which is on again with two words.
    /// </summary>
    /// <param name="confident">understand.yaml thresholds.confident: from there on a command counts as heard.</param>
    internal static Then WhatThen(Heard heard, double confidence, double confident)
    {
        if (!VisionPhrases.TurnOff.Contains(heard.Command)) return Then.DoIt;
        var loses = heard.Command is VisionCommand.CameraOff or VisionCommand.GesturesOff;
        var enough = heard.IsNear ? loses ? confident : 0.45 : loses ? 0.45 : 0;
        return confidence >= enough ? Then.DoIt : confidence >= 0.30 ? Then.Ask : Then.Nothing;
    }

    /// <summary>The question for Block 9. As sure as a command that runs, because that is what it asks about, and otherwise it would be dropped.</summary>
    internal static Intent Ask(SpeechResult speech, VisionCommand command, int intentId, int snapshotId, long nowMs) => new()
    {
        TMs = nowMs, IntentId = intentId, UtteranceId = speech.UtteranceId, SnapshotId = Math.Max(1, snapshotId),
        Source = IntentSource.Speech, Kind = IntentKind.Command, Action = IntentAction.SetMode, Target = null,
        Args = new() { [SafetyGate.HostSwitchArg] = VisionPhrases.Wire(command), ["heard"] = speech.Text },
        Confidence = Math.Max(speech.Confidence, new SafetyOptions().RunAt),
        TStartMs = Math.Min(nowMs, speech.TMs - speech.LatencyMs - speech.AudioMs), TEndMs = nowMs,
    };

    /// <summary>For the bar, when it is off already: what the user can say.</summary>
    internal static string SayInstead(VisionCommand off) => off switch
    {
        VisionCommand.PointerOff => "Pointing is off. Say “start pointing”.",
        VisionCommand.CameraOff => "The camera is off. Say “camera on”.",
        VisionCommand.GesturesOff => "Gestures are off. Say “gestures on”.",
        _ => "Clicking by holding still is off. Say “dwell on”.",
    };

    /// <summary>"Turn the camera off".</summary>
    internal static string Title(string command) => command switch
    {
        "camera_off" => "Turn the camera off",
        "gestures_off" => "Turn gestures off",
        "pointer_off" => "Stop pointing",
        _ => "Stop clicking by holding still",
    };

    internal static string Did(string command) => command switch
    {
        "camera_off" => "Turned the camera off",
        "gestures_off" => "Turned gestures off",
        "pointer_off" => "Stopped pointing",
        _ => "Stopped clicking by holding still",
    };
}
