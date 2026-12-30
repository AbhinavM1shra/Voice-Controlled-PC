using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Vision;

namespace Assistant.Voice;

/// <summary>
/// "Quit voice control" and the like (24 Dec 2026): the words for this program itself. "Close" alone means the window in front, so nobody could end the
/// microphone and the camera by voice. They are not in commands.yaml, because the language model learns from that. It always asks first.
/// </summary>
internal static class HostWords
{
    /// <summary>
    /// What the user says for this program when it is to quit. The app is called "Cue" since 30 Dec 2026, and these words stayed as they were: the user's
    /// decision. The speech model writes "Q" or "queue" for "Cue", and those are words of other apps, too.
    /// </summary>
    internal const string SaidName = "voice control";

    private static readonly string[] Verbs = ["close", "quit", "exit"];

    /// <summary>What may come before it. Said without the language model too, which may be off or loading.</summary>
    private static readonly string[] Politely = ["could you ", "can you ", "would you ", "will you ", "i want to ", "i would like to ", "i'd like to "];

    /// <summary>These words, said alone, ask this program to quit.</summary>
    /// <param name="name">What it is called in these words: <see cref="SaidName"/>.</param>
    internal static bool AsksToQuit(string text, string name)
    {
        var said = Said(text);
        return Verbs.Any(verb => said.StartsWith(verb + " ", StringComparison.Ordinal) && NamesOf(name).Contains(said[(verb.Length + 1)..]));
    }

    /// <summary>
    /// "Quit" that was heard as "quite", "quiet" or "quick" (28 Dec 2026: then the language model made "close the window" of it, and the app went on listening
    /// without a window). Only the first word may be another one, and it has to begin like the right one. For command mode: in a text they are words to type.
    /// </summary>
    internal static bool MayAskToQuit(string text, string name)
    {
        var said = Said(text);
        var space = said.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0 || !NamesOf(name).Contains(said[(space + 1)..])) return false;
        var first = said[..space];
        return Verbs.Any(verb => first.StartsWith(verb[..2], StringComparison.Ordinal) && LevenshteinControlMatcher.Similarity(first, verb) >= 0.55);
    }

    /// <summary>
    /// The one thing that was understood is to close a window, and the words end with this program's name ("could you please close voice control"): whoever
    /// says that means the program. Closing its window would leave the microphone and the camera on. "Close this window" still closes only the window.
    /// </summary>
    internal static bool MeansToQuit(string text, string name, IReadOnlyList<Intent?> understood)
    {
        if (understood is not [{ Action: IntentAction.CloseWindow }]) return false;
        var said = VisionPhrases.Normalize(text);
        return NamesOf(name).Any(n => said.EndsWith(" " + n, StringComparison.Ordinal));
    }

    private static string Said(string text)
    {
        var said = VisionPhrases.Normalize(text);
        return Politely.FirstOrDefault(p => said.StartsWith(p, StringComparison.Ordinal)) is { } polite ? VisionPhrases.Normalize(said[polite.Length..]) : said;
    }

    private static string[] NamesOf(string name)
    {
        var called = VisionPhrases.Normalize(name);
        return [called, $"{called} app", $"the {called} app", "the assistant", "assistant", "the assistant app", "assistant app"];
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
