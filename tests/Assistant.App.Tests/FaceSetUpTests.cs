using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Setting up face and hands on pages of our own (24 Dec 2026). The camera is made up: the tests say what it sees and how measuring goes.</summary>
public sealed class FaceSetUpTests : IDisposable
{
    private const string Choose = "face-and-hands/01-choose-what-to-use", SitInView = "face-and-hands/02-sit-in-view", Dots = "face-and-hands/03-look-at-the-dots", Gesture = "face-and-hands/04-practise-a-gesture", OneFinger = "face-and-hands/05-practise-hands";

    private static readonly PcFeature Here = new(true, null, 900_000_000);

    private static readonly PcLook Good = new("Windows 11", "Intel Core Ultra 7", "32 GB", "200 GB", 2, 1, Here, Here, Here);

    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Open(Action<SetUpView, RealSetUp, FakeVoice, ConnectedSettings> check, VoiceSettings? saved = null, PcLook? pc = null, string screen = Choose, IModels? models = null, bool? cameraIs = null) => Wpf.Run(() =>
    {
        var voice = new FakeVoice(VoiceState.Ready)
        {
            SetUp = new SetUpParts(new SetUpProgress(_folder), new OwnProfile(_folder, 1000), new WindowsUser(), () => Task.FromResult(pc ?? Good)), Models = models ?? FakeModels.AllByHand(),
        };
        voice.Now = voice.Now with { Camera = cameraIs };
        var file = SettingsFile.Open(Path.Combine(_folder, "settings.json"));
        if (saved is not null)
        {
            file.Save(new AppSettings { Voice = saved });
            file.Saved.Wait();
            file = SettingsFile.Open(Path.Combine(_folder, "settings.json"));
        }
        var live = new LiveSettings(file, voice);
        voice.Shown = live.Shown;
        using var errors = new WpfErrors();
        var model = new RealSetUp(new PretendApp(), voice, live, RealSetUp.For(screen));
        var window = new SetUpWindow(new SetUpView(model.StartAt(screen), model));
        InWindow(window, () => check(window.View, model, voice, live.Shown));
        Assert.Null(voice.Practises);
        errors.AssertNone();
        file.Saved.Wait();
    });

    private static void At(RealSetUp model, string page)
    {
        LiveAppTests.Until(() => model.CurrentScreen == page);
        Stage.Wait();
    }

    private static string Shown(DependencyObject view) => string.Join(" | ", Look.All<TextBlock>(view).Where(t => t.IsVisible).Select(t => t.Text).Where(t => t.Length > 0));

    private static void See(FakeVoice voice, bool face = true, bool hand = true, double light = 0.5)
    {
        voice.Practises!.OnCamera(face, hand, light);
        Stage.Wait();
    }

    private static void Tell(FakeVoice voice, FaceMeasured now)
    {
        voice.Practises!.OnMeasured(now);
        Stage.Wait();
    }

    // As the space bar and "click hand gestures" do it.
    private static void Toggle(ToggleButton button)
    {
        ((System.Windows.Automation.Provider.IToggleProvider)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
        Stage.Wait();
    }

    [Fact]
    public void The_whole_way_and_then_the_pointer_works() => Open((view, model, voice, settings) =>
    {
        Assert.Contains("guide the face", voice.Asked);
        Assert.False(settings.FaceAndHands.IsOn);
        Assert.Equal(["Choose", "Camera", "Point", "Face", "Hands"], Look.All<StepBar>(view).Single().Names);
        Click(Called(view, "Next"));
        At(model, SitInView);
        // Now the camera opens.
        Assert.True(settings is { FaceAndHands.IsOn: true, PointWithHead.IsOn: true, FaceGestures.IsOn: true, HandGestures.IsOn: true });
        Assert.Contains("The camera is starting. This takes a few seconds.", Shown(view));
        See(voice, hand: false);
        Assert.Contains("Face found | No hand yet. Hold one up | Enough light", Shown(view));
        See(voice);
        Assert.Contains("Hand found", Shown(view));
        Click(Called(view, "Next"));

        At(model, Dots);
        // Measured as soon as somebody is there, and once.
        Assert.DoesNotContain("measure Head", voice.Asked);
        See(voice);
        See(voice);
        Assert.Single(voice.Asked, a => a == "measure Head");
        Tell(voice, new FaceMeasured(FaceMeasure.Head, 3, 0.4));
        Assert.Contains("Dot 3 of 5", Shown(view));
        Assert.Equal((3, 0.4), (Look.All<DotMap>(view).Single().Point, Look.All<DotMap>(view).Single().Progress));
        Assert.False(model.CanMeasureAgain);
        Tell(voice, new FaceMeasured(FaceMeasure.Head, 5, 1, IsDone: true));
        Assert.Contains("That’s all five.", Shown(view));
        Click(Called(view, "Next"));

        At(model, Gesture);
        See(voice);
        Assert.Contains("measure Gesture raise_eyebrows", voice.Asked);
        Assert.Contains("Raise your eyebrows, then relax | This clicks whatever is outlined.", Shown(view));
        Tell(voice, new FaceMeasured(FaceMeasure.Gesture, Rests: false, Level: 0.7));
        Assert.Contains("Now, as far as you can", Shown(view));
        Assert.Equal(0.7, Look.All<ProgressBar>(view).Single().Value);
        Tell(voice, new FaceMeasured(FaceMeasure.Gesture, Rests: false, Times: 1));
        Assert.Contains("First one done. Once more", Shown(view));
        Tell(voice, new FaceMeasured(FaceMeasure.Gesture, IsDone: true));
        Assert.Contains("Done. It knows how far you can move", Shown(view));
        Click(Called(view, "Next"));

        At(model, OneFinger);
        See(voice, hand: false);
        Assert.Contains("Hold one hand up, in view of the camera", Shown(view));
        voice.Practises!.OnGesture("scroll_down");
        voice.Practises.OnGesture("volume_up"); // another gesture is no scrolling
        Stage.Wait();
        Assert.Contains("It’s scrolling", Shown(view));
        Assert.Equal(0.08, Look.All<PageSketch>(view).Single().Place, 3);
        var closed = false;
        Window.GetWindow(view)!.Closed += (_, _) => closed = true;
        Click(Called(view, "Finish"));
        LiveAppTests.Until(() => closed);
        Assert.Equal("the face is done, and the head points", voice.Asked[^1]);
        Assert.True(settings.FaceAndHands.IsOn);
    });

    /// <summary>"Not now" on any page, and closing the window: no measuring goes on, and the camera is as it was.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    public void Leaving_ends_the_measuring_and_puts_the_camera_back(int page, bool byClosing) => Open((view, model, voice, settings) =>
    {
        for (var i = 1; i < page; i++)
        {
            Click(Called(view, "Next"));
            Stage.Wait();
            See(voice);
        }
        Assert.Equal(page > 1, settings.FaceAndHands.IsOn);
        var closed = false;
        Window.GetWindow(view)!.Closed += (_, _) => closed = true;
        if (byClosing) Window.GetWindow(view)!.Close();
        else Click(Called(view, "Not now"));
        LiveAppTests.Until(() => closed);
        Assert.False(settings.FaceAndHands.IsOn);
        Assert.Equal("the face is done", voice.Asked.Last(a => a.Contains("the face is done", StringComparison.Ordinal)));
        Assert.True(voice.Asked.LastIndexOf("measure Nothing") > voice.Asked.FindLastIndex(a => a is "measure Head" || a.StartsWith("measure Gesture", StringComparison.Ordinal)));
    });

    /// <summary>It was on, but the camera had been turned off: then it is turned on for this, and off again.</summary>
    [Fact]
    public void A_camera_that_was_off_is_off_again_afterwards() => Open((view, model, voice, settings) =>
    {
        // What was chosen before is shown, and comes back.
        Assert.Equal((true, false, true), (model.WantsPointing.IsOn, model.WantsFace.IsOn, model.WantsHands.IsOn));
        model.WantsFace.IsOn = true;
        Click(Called(view, "Next"));
        At(model, SitInView);
        Assert.Contains("turn the camera on", voice.Asked);
        Assert.True(settings.FaceGestures.IsOn);
        Click(Called(view, "Not now"));
        LiveAppTests.Until(() => voice.Asked.Contains("turn the camera off"));
        Assert.True(settings is { FaceAndHands.IsOn: true, FaceGestures.IsOn: false });
    }, saved: new VoiceSettings(FaceAndHands: true) { FaceGestures = false }, cameraIs: false);

    [Fact]
    public void Only_what_was_chosen_has_a_page() => Open((view, model, voice, settings) =>
    {
        foreach (var name in (string[])["Face gestures", "Point with your head", "Hand gestures"]) Toggle(Look.All<ToggleButton>(view).Single(t => NameOf(t).StartsWith(name, StringComparison.Ordinal)));
        Click(Called(view, "Next"));
        Stage.Wait();
        Assert.Equal((Choose, "Choose at least one, or press “Not now”."), (model.CurrentScreen, model.WhyNot));
        model.WantsFace.IsOn = true;
        Click(Called(view, "Next"));
        At(model, SitInView);
        Click(Called(view, "Next"));
        At(model, Gesture); // no dots
        Click(Called(view, "Back"));
        At(model, SitInView);
        Click(Called(view, "Next"));
        At(model, Gesture);
        Click(Called(view, "Finish")); // and no hands
        Assert.Equal("the face is done", voice.Asked[^1]); // the head points at nothing
        Assert.Equal((false, true, false), (settings.PointWithHead.IsOn, settings.FaceGestures.IsOn, settings.HandGestures.IsOn));
    });

    [Fact]
    public void One_that_cannot_be_made_is_left_off() => Open((view, model, voice, settings) =>
    {
        Click(Called(view, "Next"));
        model.Show(Gesture);
        Stage.Wait();
        See(voice);
        Click(Called(view, "I can’t make this one"));
        At(model, OneFinger);
        Assert.DoesNotContain("raise_eyebrows", settings.Gestures.On.Split(' '));
        Assert.Contains("smile", settings.Gestures.On.Split(' '));
        // Another time it asks for the next one that is on.
        Click(Called(view, "Back"));
        At(model, Gesture);
        Assert.Contains("Smile, then relax | This starts listening.", Shown(view));
        See(voice);
        Assert.Contains("measure Gesture smile", voice.Asked);
        // It stays off, also after "Not now".
        Click(Called(view, "Not now"));
        Assert.DoesNotContain("raise_eyebrows", settings.Gestures.On.Split(' '));
    });

    [Theory]
    [InlineData((int)FaceProblem.NoFace, "It can’t see your face. Sit in view of the camera.")]
    [InlineData((int)FaceProblem.TooSmall, "It didn’t see your head turn enough. Turn it a little further to each dot.")]
    public void What_did_not_work_can_be_tried_again(int problem, string words) => Open((view, model, voice, _) =>
    {
        Click(Called(view, "Next"));
        model.Show(Dots);
        See(voice);
        Tell(voice, new FaceMeasured(FaceMeasure.Head, 5, 1, IsDone: true, Problem: (FaceProblem)problem));
        Assert.Contains(words, Shown(view));
        // Not by itself: the user is told first.
        See(voice);
        Assert.Single(voice.Asked, a => a == "measure Head");
        Click(Called(view, "Try again"));
        Assert.Equal(2, voice.Asked.Count(a => a == "measure Head"));
        Stage.Wait();
        Assert.Contains("Dot 1 of 5", Shown(view));
        // What comes late from the page before says nothing on the next one.
        model.Show(Gesture);
        Tell(voice, new FaceMeasured(FaceMeasure.Head, 2, 0.5));
        Assert.Contains("Relax your face", Shown(view));
    });

    [Fact]
    public void A_pc_that_cannot_do_it_says_what_works_without()
    {
        var weak = Good with { FaceAndHands = new PcFeature(false, "Needs an Intel graphics chip", null) };
        Open((view, model, voice, settings) =>
        {
            At(model, "face-and-hands/07-if-this-pc-cant-do-it");
            Assert.Contains("This PC can’t follow gestures | Needs an Intel graphics chip", Shown(view));
            Assert.False(settings.FaceAndHands.IsOn);
            Assert.Equal("the face is done", voice.Asked[^1]);
            var closed = false;
            Window.GetWindow(view)!.Closed += (_, _) => closed = true;
            Click(Called(view, "Carry on"));
            LiveAppTests.Until(() => closed);
        }, pc: weak);
    }

    /// <summary>Everything has a name to say, and can be reached with Tab. Enter is the coloured button.</summary>
    [Fact]
    public void By_voice_and_by_keyboard() => Open((view, model, voice, _) =>
    {
        foreach (var (page, names) in (List<(string, string[])>)[(Choose, ["Face gestures", "Point with your head", "Hand gestures", "Camera", "Not now", "Next"]), (SitInView, ["Back", "Not now", "Next"]), (Dots, ["Back", "Not now", "Next"]),
            (Gesture, ["I can’t make this one", "Back", "Not now", "Next"]), (OneFinger, ["Back", "Not now", "Finish"])])
        {
            model.Show(page);
            Stage.Wait();
            var controls = Look.All<Control>(view).Where(c => c is ButtonBase or ComboBox && c is { IsVisible: true, IsEnabled: true, Focusable: true } && c.TemplatedParent is not ComboBox).ToList();
            var said = controls.Select(NameOf).ToList();
            foreach (var name in names) Assert.Contains(said, s => s.StartsWith(name, StringComparison.Ordinal));
            Assert.All(controls, c => Assert.True(c.IsTabStop));
            Assert.True(Look.All<Button>(view).Single(b => b.IsDefault).IsVisible);
        }
    });

    // ---- 06: the gesture guide -------------------------------------------------------------------------------------------

    [Fact]
    public void The_guide_shows_what_is_really_on_from_the_same_list() => Wpf.Run(() =>
    {
        var settings = new ConnectedSettings(new AppSettings { Voice = new VoiceSettings(FaceAndHands: true) });
        var guide = new GestureGuideViewModel(settings, isReal: true);
        Assert.Equal(("Start with these six", 6, "Turn these on when you’re ready", ""), (guide.OnTitle, guide.On.Count, guide.OffTitle, guide.Message));
        Assert.All(guide.On.Concat(guide.Off), g => Assert.Contains(g, settings.Gestures.All)); // the very same ones
        Assert.Equal(settings.Gestures.All.Count(), guide.On.Count + guide.Off.Count);
        var stage = new Stage(new GestureGuideView { DataContext = guide }, 1120, 890);
        try
        {
            Assert.DoesNotContain("Rock sign", string.Join('|', Cards(0)));
            settings.Gestures.All.Single(g => g.Id == "rock_sign").Use.IsOn = true; // in "Change gestures"
            Stage.Wait();
            stage.View.UpdateLayout();
            Assert.Contains("Rock sign", Cards(0));
            Assert.Equal("These are on", guide.OnTitle);
            // The hands are off as a whole: then none of theirs is really on.
            settings.HandGestures.IsOn = false;
            Assert.Equal(["Smile", "Raise your eyebrows"], guide.On.Select(g => g.Name));
            Assert.Equal("Hand gestures are off. You can turn them on on the page Face and hands.", guide.Message);
            settings.FaceAndHands.IsOn = false;
            Assert.Empty(guide.On);
            Assert.StartsWith("Face and hands is off", guide.Message, StringComparison.Ordinal);
        }
        finally
        {
            stage.Dispose();
        }

        List<string> Cards(int list) => [.. Look.All<GestureCard>(Look.All<Repeater>(stage.View).ElementAt(list)).Select(c => c.Title)];
    });
}
