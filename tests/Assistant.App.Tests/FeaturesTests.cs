using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;
using Assistant.Voice;

namespace Assistant.App.Tests;

/// <summary>Part A, step 1: the page Features. What the engine makes of it is tested with the engine (FeatureChoicesTests).</summary>
public sealed class FeaturesTests() : PageTest("settings/03-features")
{
    [Fact]
    public void Each_part_says_how_large_it_is_on_this_pc()
    {
        var models = Path.Combine(Folder, "models");
        Directory.CreateDirectory(Path.Combine(models, "vision"));
        using (var file = File.Create(Path.Combine(models, "vision", "face_detector.tflite"))) file.SetLength(5 << 20);
        Page((page, _) =>
        {
            Wait(() => Row(page, "Face and hands").Help != "Smile, point and swipe");
            Assert.Equal("Smile, point and swipe. 5 MB", Row(page, "Face and hands").Help);
            Assert.Equal("Commands and dictation. Not on this PC. Downloading it comes later", Row(page, "Talking and typing").Help);
            Assert.Equal("“Tell Rahul I’m running late” in one go. Not on this PC. Downloading it comes later", Row(page, "Longer requests").Help);
        }, new FakeVoice(VoiceState.Ready) { Parts = new RealParts(new PartsOnDisk(models, Folder, Folder)) });
    }

    [Theory]
    [InlineData(1L, "1 MB")]
    [InlineData(661L << 20, "661 MB")]
    [InlineData((1L << 30) - 1, "1024 MB")]
    [InlineData(1L << 30, "1.0 GB")]
    [InlineData(4_509_715_661L, "4.2 GB")]
    public void Sizes_are_in_words_of_windows(long bytes, string words) => Assert.Equal(words, FeaturesViewModel.Size(bytes));

    [Fact]
    public void The_parts_can_be_turned_off_and_the_file_keeps_it()
    {
        Page((page, voice) =>
        {
            Assert.DoesNotContain(Look.All<SettingsRow>(page).Where(r => r.IsVisible), r => r.Title == "Smart steps"); // the same as longer requests
            foreach (var (row, off) in ((string, Func<VoiceSettings, bool>)[])[("Dictation", s => !s.Dictation), ("Point and say “click this”", s => !s.ClickThis), ("Lists and bold by voice", s => !s.ListsByVoice)])
            {
                var box = Box(page, row);
                Assert.Equal((true, true), (box.IsChecked, box.IsEnabled));
                Toggle(box);
                Assert.True(off(voice.Used[^1]), row);
            }
            // Dictation and lists are read when the engine starts, and the row says so.
            voice.Now = voice.Now with { IsRestarting = true };
            Stage.Wait();
            Assert.Equal(("Starting again…", false), (Row(page, "Dictation").Help, Box(page, "Dictation").IsEnabled));
            voice.Now = voice.Now with { IsRestarting = false };
            Stage.Wait();
            Assert.Equal("Types what you say into text boxes", Row(page, "Dictation").Help);
        });
        Page((page, _) => Assert.All((string[])["Dictation", "Point and say “click this”", "Lists and bold by voice"], row => Assert.False(Box(page, row).IsChecked)));
    }

    /// <summary>Next to the camera's gestures pointing is a switch; alone it is all there is of them, so then the engine starts again.</summary>
    [Fact]
    public void Click_this_starts_the_engine_again_only_without_the_camera()
    {
        var with = new VoiceSettings(FaceAndHands: true);
        Assert.False((with with { ClickThis = false }).NeedsRestartFrom(with));
        Assert.True((new VoiceSettings() with { ClickThis = false }).NeedsRestartFrom(new VoiceSettings()));
        Assert.True(new VoiceSettings().NeedsRestartFrom(with));
        Assert.True((new VoiceSettings() with { Dictation = false }).NeedsRestartFrom(new VoiceSettings()));
        Assert.True((new VoiceSettings() with { ListsByVoice = false }).NeedsRestartFrom(new VoiceSettings()));
    }
}
