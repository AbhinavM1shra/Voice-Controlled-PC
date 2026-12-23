using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Part A, steps 2 and 3: the page Face and hands and the window Change gestures. What the lane makes of it is in LaneChoicesTests.</summary>
public sealed class FaceAndHandsTests() : PageTest("settings/07-face-and-hands")
{
    private const string Head = "Point with your head", Face = "Face gestures", Hand = "Hand gestures", Hold = "Click by holding still";

    [Fact]
    public void The_list_has_the_cameras_and_says_when_the_chosen_one_is_missing()
    {
        var voice = On();
        Page((page, _) =>
        {
            var list = Look.All<ComboBox>(page).Single();
            Assert.Equal("The one in front", Names(list));
            Plug("Integrated Camera", "USB camera");
            Assert.Equal("The one in front|Integrated Camera|USB camera", Names(list));
            Assert.Equal("No images are saved", Row(page, "Camera").Help);
            list.SelectedIndex = 2;
            Assert.Equal("USB camera", voice.Used[^1].Camera);
            Plug("Integrated Camera");
            Assert.Equal("“USB camera” isn’t connected, so it uses the one in front", Row(page, "Camera").Help);
            Assert.Equal("USB camera", list.SelectedItem.ToString());
            Plug();
            Assert.Equal("No camera found", Row(page, "Camera").Help);
        }, voice);
        // The next time it is still the chosen one, and it says so right away.
        voice.PlugInCameras("Integrated Camera");
        Page((page, _) => Assert.Equal("“USB camera” isn’t connected, so it uses the one in front", Row(page, "Camera").Help), voice);

        static string Names(ComboBox list) => string.Join('|', list.Items.Cast<object>());

        void Plug(params string[] cameras)
        {
            voice.PlugInCameras(cameras);
            Stage.Wait();
        }
    }

    [Fact]
    public void Each_of_the_three_can_be_off_alone_and_all_three_off_is_said()
    {
        TurnOn();
        Page((page, voice) =>
        {
            Assert.Equal("", page.Message);
            foreach (var (row, now) in ((string, Func<VoiceSettings, bool>)[])[(Head, s => s.PointWithHead), (Face, s => s.FaceGestures), (Hand, s => s.HandGestures)])
            {
                Toggle(Box(page, row));
                Assert.False(now(voice.Used[^1]));
                Assert.True(voice.Used[^1] is { UsesCamera: true, FaceAndHands: true });
                Toggle(Box(page, row));
                Assert.True(now(voice.Used[^1]));
            }
            foreach (var row in (string[])[Head, Face, Hand]) Toggle(Box(page, row));
            Assert.False(voice.Used[^1].UsesCamera);
            Assert.Equal("Pointing, face gestures and hand gestures are all off, so the camera stays off.", page.Message);
            Assert.False(Called(page, "Show").IsEnabled);
        });
    }

    [Fact]
    public void Without_face_and_hands_the_page_says_where_to_turn_it_on_and_can_be_set_before()
    {
        Page((page, voice) =>
        {
            Assert.Equal("Face and hands is off. You can turn it on in Features.", page.Message);
            Assert.Equal((false, false), (Called(page, "Show").IsEnabled, Called(page, "Set up again").IsEnabled));
            Assert.True(Called(page, "Change gestures").IsEnabled);
            Toggle(Box(page, Hand));
            Assert.False(voice.Used[^1].HandGestures);
        });
    }

    [Fact]
    public void Holding_still_and_steadiness_are_about_the_pointer_of_the_head()
    {
        TurnOn();
        Page((page, voice) =>
        {
            var slider = Look.All<Slider>(page).Single();
            Assert.Equal((70, true), (slider.Value, slider.IsEnabled));
            slider.Value = 41.6;
            Assert.Equal(42, voice.Used[^1].Steadiness);
            Toggle(Box(page, Hold));
            Assert.True(voice.Used[^1].ClickByHolding);
            Toggle(Box(page, Head));
            Assert.Equal(("Only when you point with your head", false, false), (Row(page, Hold).Help, Box(page, Hold).IsEnabled, slider.IsEnabled));
            Toggle(Box(page, Head));
            Assert.Equal(("Clicks after 1 second on the same button", true, true), (Row(page, Hold).Help, Box(page, Hold).IsEnabled, slider.IsEnabled));
            Toggle(Box(page, "Turn off when no one’s there"));
            Assert.False(voice.Used[^1].CameraOffWhenAway);
        });
        Page((page, _) =>
        {
            Assert.Equal(42, Look.All<Slider>(page).Single().Value);
            Assert.Equal((true, false), (Box(page, Hold).IsChecked, Box(page, "Turn off when no one’s there").IsChecked));
        });
    }

    [Fact]
    public void Show_opens_and_closes_the_picture_and_follows_it_when_the_user_closes_it()
    {
        TurnOn();
        Page((page, voice) =>
        {
            Click(Called(page, "Show"));
            Assert.Equal("show the camera", voice.Asked[^1]);
            voice.Now = voice.Now with { IsCameraShown = true };
            Stage.Wait();
            Click(Called(page, "Hide"));
            Assert.Equal("hide the camera", voice.Asked[^1]);
            voice.Now = voice.Now with { IsCameraShown = false };
            Stage.Wait();
            Assert.True(Called(page, "Show").IsEnabled);
            Click(Called(page, "Set up again"));
            Assert.Equal("set up the face", voice.Asked[^1]);
            Toggle(Box(page, Head));
            Toggle(Box(page, Face));
            Assert.Equal((false, true), (Called(page, "Set up again").IsEnabled, Called(page, "Show").IsEnabled)); // hands need no set-up
        });
    }

    /// <summary>Only for a face or a hand that it didn't look for before the engine starts again.</summary>
    [Fact]
    public void What_needs_a_new_start()
    {
        var on = new VoiceSettings(FaceAndHands: true);
        Assert.False((on with { PointWithHead = false }).NeedsRestartFrom(on));
        Assert.False((on with { FaceGestures = false, Gestures = "smile", Steadiness = 3, Camera = "x", ClickByHolding = true, CameraOffWhenAway = false }).NeedsRestartFrom(on));
        Assert.True((on with { HandGestures = false }).NeedsRestartFrom(on));
        Assert.True((on with { PointWithHead = false, FaceGestures = false }).NeedsRestartFrom(on));
        Assert.True(new VoiceSettings().NeedsRestartFrom(on));
        // Without the camera none of it is used now, and all three off is the same as that.
        var off = new VoiceSettings();
        Assert.False((off with { HandGestures = false, Camera = "x" }).NeedsRestartFrom(off));
        Assert.False((on with { PointWithHead = false, FaceGestures = false, HandGestures = false }).NeedsRestartFrom(off));
    }

    [Fact]
    public void The_gestures_window_turns_each_on_or_off_and_puts_the_six_back()
    {
        TurnOn();
        var show = Windows.ShowOnTop;
        try
        {
            Page((page, voice) =>
            {
                Windows.ShowOnTop = opened => InWindow(opened, () =>
                {
                    using var errors = new WpfErrors();
                    var view = (GesturesView)opened.Content;
                    var rows = Look.All<SettingsRow>(view).ToList();
                    Assert.Equal(18, rows.Count);
                    Assert.Equal("Smile|Raise your eyebrows|Thumbs up|Thumbs down|One finger|Three fingers", On(rows));
                    Assert.Equal("Yes, but not to anything risky. Louder if nothing’s being asked", rows.Single(r => r.Title == "Thumbs up").Help);
                    Toggle(Look.All<CheckBox>(rows.Single(r => r.Title == "Smile")).Single());
                    Toggle(Look.All<CheckBox>(rows.Single(r => r.Title == "Rock sign")).Single());
                    Assert.Equal("raise_eyebrows thumbs_up thumbs_down one_finger three_fingers rock_sign", voice.Used[^1].Gestures);
                    Click(Called(view, "Put back as they were"));
                    Assert.Equal(new VoiceSettings().Gestures, voice.Used[^1].Gestures);
                    Assert.Equal("Smile|Raise your eyebrows|Thumbs up|Thumbs down|One finger|Three fingers", On(rows));
                    Toggle(Look.All<CheckBox>(rows.Single(r => r.Title == "Smile")).Single());
                    errors.AssertNone();
                });
                Click(Called(page, "Change gestures"));
                Stage.Wait();
            });
            Page((_, _) => { }, opened: (_, live) => Assert.False(live.Shown.Gestures.Face[0].Use.IsOn));
        }
        finally
        {
            Windows.ShowOnTop = show;
        }

        static string On(List<SettingsRow> rows) => string.Join('|', rows.Where(r => Look.All<CheckBox>(r).Single().IsChecked == true).Select(r => r.Title));
    }

    /// <summary>The names in the window are the engine's, all of them.</summary>
    [Fact]
    public void Every_gesture_of_the_engine_is_in_the_window() =>
        Assert.Equal(GestureList.All.Order(), new GestureSwitches().All.Select(g => g.Id).Order());

    private void TurnOn() => Page((_, _) => { }, On(), opened: (_, live) => live.Shown.FaceAndHands.IsOn = true);

    private static FakeVoice On() => new(VoiceState.Ready);
}
