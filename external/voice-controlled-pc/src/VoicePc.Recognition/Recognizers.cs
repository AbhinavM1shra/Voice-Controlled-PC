namespace VoicePc.Recognition;

/// <summary>One token of a recogniser's output with what the decoder knows about it.</summary>
/// <param name="Text">Token text; a leading space marks the start of a word (SentencePiece "▁").</param>
/// <param name="Start">Start time in seconds from the start of the decoded audio, or NaN when unknown.</param>
/// <param name="Duration">Duration in seconds (TDT models), or null.</param>
/// <param name="LogProb">Natural-log probability of the token, or null when the decoder reports none.</param>
public readonly record struct RecognizedToken(string Text, float Start, float? Duration, float? LogProb);

/// <summary>What a recogniser returned for one stretch of audio.</summary>
public sealed record RecognitionResult(string Text, IReadOnlyList<RecognizedToken> Tokens, TimeSpan DecodeTime);

/// <summary>
/// A recogniser that decodes a whole utterance at once (Layer 3's final pass). Called from one
/// thread at a time.
/// </summary>
public interface ISegmentRecognizer : IDisposable
{
    /// <summary>Short name for traces and the status bar.</summary>
    string Name { get; }

    /// <summary>True when <see cref="Recognize"/> honours hotwords (contextual biasing).</summary>
    bool SupportsHotwords { get; }

    /// <summary>Decodes 16 kHz mono audio. <paramref name="hotwords"/> biases this decode only.</summary>
    RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null);
}

/// <summary>A streaming recogniser that produces text while audio arrives (Layer 3's live captions).</summary>
public interface IStreamingRecognizer : IDisposable
{
    string Name { get; }

    /// <summary>Starts recognising a new utterance.</summary>
    IStreamingSession StartSession();
}

/// <summary>One utterance being recognised as it is spoken. Called from one thread at a time.</summary>
public interface IStreamingSession : IDisposable
{
    /// <summary>Feeds 16 kHz mono audio and decodes whatever is ready. Returns the text so far.</summary>
    string Accept(float[] samples);

    /// <summary>No more audio: decodes the rest and returns the final text.</summary>
    string Finish();
}
