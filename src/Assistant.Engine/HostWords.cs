using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice;

/// <summary>
/// "Quit voice control" and the like (24 Dec 2026): the words for this program itself. "Close" alone means the window in front, so nobody could end the
/// microphone and the camera by voice. They are not in commands.yaml, because the language model learns from that. It always asks first.
/// </summary>
internal static class HostWords
{
    private static readonly string[] Verbs = ["close", "quit", "exit"];

    /// <summary>These words, said alone, ask this program to quit.</summary>
    /// <param name="name">What the program is called: "Voice control".</param>
    internal static bool AsksToQuit(string text, string name)
    {
        var said = VisionPhrases.Normalize(text);
        var called = VisionPhrases.Normalize(name);
        string[] names = [called, $"{called} app", $"the {called} app", "the assistant", "assistant", "the assistant app", "assistant app"];
        return Verbs.Any(verb => said.StartsWith(verb + " ", StringComparison.Ordinal) && names.Contains(said[(verb.Length + 1)..]));
    }

    /// <summary>
    /// The close for Block 8. How sure the words are doesn't matter: Block 9 asks in any case, and only a clear yes counts. So it is as sure as a command
    /// that runs; otherwise unsure words would be dropped without a question, or not take the place of an older one.
    /// </summary>
    internal static Intent Quit(SpeechResult speech, string name, int intentId, int snapshotId, long nowMs) => new()
    {
        TMs = nowMs, IntentId = intentId, UtteranceId = speech.UtteranceId, SnapshotId = Math.Max(1, snapshotId),
        Source = IntentSource.Speech, Kind = IntentKind.Command, Action = IntentAction.CloseWindow, Target = null,
        Args = new() { ["app"] = name, [SafetyGate.QuitHostArg] = true },
        Confidence = Math.Max(speech.Confidence, new SafetyOptions().RunAt),
        TStartMs = Math.Min(nowMs, speech.TMs - speech.LatencyMs - speech.AudioMs), TEndMs = nowMs,
    };

    /// <summary>In the console: there it is typed.</summary>
    internal const string InTheConsole = "To quit, type “quit” in the console, or close the bar.";
}
