namespace VoicePc;

/// <summary>
/// Value placed in <c>dwExtraInfo</c> of every keyboard or mouse event this app synthesises with
/// SendInput (Layer 7). The talk-key hook ignores events that carry it, so the assistant can never
/// press its own talk key, while input injected by other assistive tools (on-screen keyboards,
/// switch interfaces) still works.
/// </summary>
public static class InputMarker
{
    /// <summary>"VPC1" in ASCII.</summary>
    public const nuint Value = 0x56504331;
}
