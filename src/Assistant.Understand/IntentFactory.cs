using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Understand;

internal static class IntentFactory
{
    public static Intent Make(
        SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock,
        IntentKind kind, IntentAction action, IntentTarget? target, JsonObject args,
        double confidence, (long Start, long End) span) =>
        new()
        {
            TMs = clock.NowMs,
            IntentId = intentId,
            UtteranceId = speech.UtteranceId,
            SnapshotId = screen.SnapshotId,
            Source = IntentSource.Speech,
            Kind = kind,
            Action = action,
            Target = target,
            Args = args,
            Confidence = confidence,
            TStartMs = span.Start,
            TEndMs = span.End,
        };
}
