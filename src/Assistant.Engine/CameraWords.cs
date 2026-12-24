using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice;

/// <summary>Which words are meant for the camera and the pointer ("camera off", "stop pointing"). They never reach Part 2 or the language model.</summary>
internal static class CameraWords
{
    /// <param name="IsNear">It was not said in exactly these words: "pointer of".</param>
    internal sealed record Heard(VisionCommand Command, bool IsNear);

    /// <summary>
    /// The camera's command that these words are, said alone. Words that are only nearly right count when they turn something off, that thing is on now,
    /// and no command is called that. Not while it is paused: then the room may say them, and nobody means us.
    /// </summary>
    /// <param name="isOn">What the command would turn off is on now; null: there is neither camera nor pointer.</param>
    /// <param name="isCommand">One of Part 2's commands matches the words. Asked last.</param>
    internal static Heard? Of(string text, VisionPhrases? phrases, Func<VisionCommand, bool>? isOn, Mode? mode, Func<bool> isCommand)
    {
        if (phrases is null) return null;
        if (phrases.Match(text) is { } exact) return new(exact, false);
        return isOn is not null && mode != Mode.Sleep && phrases.MatchNear(text) is { } near && isOn(near) && !isCommand() ? new(near, true) : null;
    }
}
