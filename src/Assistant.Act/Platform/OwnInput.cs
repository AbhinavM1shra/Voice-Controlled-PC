namespace Assistant.Act.Platform;

/// <summary>
/// The value Block 10 puts in <c>dwExtraInfo</c> of every key and mouse event it sends with
/// SendInput. The partner's talk-key hook (<c>VoicePc.InputMarker.Value</c>, "VPC1" in ASCII)
/// ignores events that carry it, so the assistant's own typing can never end or cancel the user's
/// push-to-talk press. Must equal <c>VoicePc.InputMarker.Value</c> (Assistant.Voice.Tests checks).
/// FlaUI's Keyboard and Mouse cannot carry it (they always send <c>GetMessageExtraInfo()</c>), so
/// Block 10 sends all of its input itself.
/// </summary>
public static class OwnInput
{
    public const nuint Marker = 0x56504331;
}
