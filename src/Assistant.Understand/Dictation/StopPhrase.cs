using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Dictation;

/// <summary>
/// "stop dictation" at the end of hands-free speech (20 Dec 2026, understand.yaml
/// dictation.stop_phrases; idea from Hex): it ends hands-free listening and is not typed. Only when it
/// is all that was said, or stands apart: a sentence ended before it, or a pause. "They want to stop
/// dictation" is text.
/// </summary>
public static class StopPhrase
{
    /// <summary>A gap this long before the phrase sets it apart.</summary>
    private const int PauseMs = 250;

    /// <summary>The words before the phrase (none: it was said alone), or null when it was not said.</summary>
    public static SpeechResult? Strip(SpeechResult speech, IReadOnlyList<string> phrases)
    {
        var words = speech.Words;
        foreach (var phrase in phrases)
        {
            var parts = TextNorm.Parts(phrase);
            var at = words.Count - parts.Count;
            if (parts.Count == 0 || at < 0 || !words.Skip(at).SelectMany(w => TextNorm.Parts(w.W)).SequenceEqual(parts)) continue;
            if (at > 0)
            {
                var before = words[at - 1];
                var apart = before.W.TrimEnd() is { Length: > 0 } w && w[^1] is '.' or '!' or '?'
                    || (before.EndMs is { } end && words[at].StartMs is { } start && start - end >= PauseMs);
                if (!apart) continue;
            }
            var kept = words.Take(at).ToList();
            return speech with { Words = kept, Text = string.Join(' ', kept.Select(k => k.W)) };
        }
        return null;
    }
}
