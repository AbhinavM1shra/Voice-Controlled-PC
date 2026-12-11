using Assistant.Act.Platform;

namespace Assistant.Voice.Tests;

/// <summary>
/// Block 10 stamps every key and click it sends with OwnInput.Marker, and the partner's talk-key
/// hook ignores only events carrying VoicePc.InputMarker.Value. If the two drift apart, the
/// assistant's own typing ends the user's next push-to-talk press again.
/// </summary>
public class InputMarkerTests
{
    [Fact]
    public void Block_10_marks_its_input_with_the_value_the_talk_key_hook_ignores() =>
        Assert.Equal(VoicePc.InputMarker.Value, OwnInput.Marker);
}
