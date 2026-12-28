using Assistant.Contracts;

namespace Assistant.Voice;

/// <summary>
/// A clear sentence that only the language model can understand, said while the model was still loading (28 Dec 2026: three were lost in the first minute, and
/// it looked as if longer requests were off). The last one is kept, and done when the model is ready. Only the last: people say it again when nothing happens.
/// In memory only.
/// </summary>
/// <param name="App">What was in front when it was said.</param>
/// <param name="HeardIn">The stop generation then: a "stop" said since means this one, too.</param>
internal sealed record KeptSentence(SpeechResult Speech, string App, long AtMs, int HeardIn)
{
    internal enum Then
    {
        DoIt,

        /// <summary>Another window is in front by now, or it was long ago: the user says it again, if it is still wanted.</summary>
        SayItAgain,

        Nothing,
    }

    /// <summary>The model takes about 20 seconds to load, and over a minute on a busy PC.</summary>
    private const long LongestMs = 90_000;

    internal Then WhatThen(string frontNow, long nowMs, bool stopped, bool asleep) =>
        stopped || asleep ? Then.Nothing
        : nowMs - AtMs > LongestMs || !frontNow.Equals(App, StringComparison.OrdinalIgnoreCase) ? Then.SayItAgain
        : Then.DoIt;
}
