namespace VoicePc;

/// <summary>
/// Layer 4's modes (architecture doc, "Layer 4 · Mode manager and router"). Layer 2 only uses the
/// current mode to pick how long a pause ends an utterance; routing stays in Layer 4.
/// </summary>
public enum RecognitionMode
{
    /// <summary>Every utterance is a command.</summary>
    Command,

    /// <summary>Text, except isolated exact command phrases.</summary>
    Dictation,

    /// <summary>Letters, digits and symbols, ended by "done".</summary>
    Spelling,

    /// <summary>Everything is ignored except "wake up". Layer 2 keeps listening so the phrase can be heard.</summary>
    Sleep,
}
