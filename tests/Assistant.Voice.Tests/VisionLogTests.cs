using Assistant.Understand.Assist;
using Assistant.Understand.Config;

namespace Assistant.Voice.Tests;

/// <summary>Vision on demand (17 Dec 2026): the log's slm.vision says whether an image went and why, as counts and names only.</summary>
public class VisionLogTests
{
    [Fact]
    public void A_text_only_plan_logs_the_mode_and_no_image()
    {
        var vision = VoiceLog.Vision(null, decided: new SlmEscalation.VisionDecision(VisionMode.OnDemand, "none", false, 0));

        Assert.Equal("on_demand", vision["mode"]!.GetValue<string>());
        Assert.Equal("none", vision["needs_eyes_reason"]!.GetValue<string>());
        Assert.False(vision["image_sent"]!.GetValue<bool>());
        Assert.Null(vision["looks_requested"]);
        Assert.Null(vision["kb"]);
    }

    [Fact]
    public void A_look_logs_the_reason_the_count_and_the_image_sizes()
    {
        var image = new SlmImage(new byte[2048], 1280, 800, [0, 0, 1280, 800], 1, 7) { Marks = [1, 2], CaptureMs = 80 };
        var vision = VoiceLog.Vision(image, decided: new SlmEscalation.VisionDecision(VisionMode.OnDemand, "look_tool", true, 1));

        Assert.Equal("look_tool", vision["needs_eyes_reason"]!.GetValue<string>());
        Assert.True(vision["image_sent"]!.GetValue<bool>());
        Assert.Equal(1, vision["looks_requested"]!.GetValue<int>());
        Assert.Equal(2, vision["kb"]!.GetValue<int>());
        Assert.Equal(80, vision["capture_ms"]!.GetValue<long>());
    }

    [Fact]
    public void Mode_always_and_off_are_named_as_in_the_config()
    {
        Assert.Equal("always", VoiceLog.Vision(null, decided: new(VisionMode.Always, "none", true, 0))["mode"]!.GetValue<string>());
        Assert.Equal("off", VoiceLog.Vision(null, decided: new(VisionMode.Off, "none", false, 0))["mode"]!.GetValue<string>());
    }
}
