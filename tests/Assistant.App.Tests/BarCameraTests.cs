using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Assistant.Bar;
using Assistant.Theme;
using VoicePc;

namespace Assistant.App.Tests;

/// <summary>Stage 6, step 4: "Camera on" whenever the camera runs, and the small message for what a gesture did.</summary>
public class BarCameraTests
{
    private static CameraIs Camera(bool on) => new(MonoClock.Now, on, on, on, false, "Raise your eyebrows", on);

    private static bool IsLit(BarStage stage) => stage.See(c => c.Windows.Single(w => w.Title.EndsWith("camera", StringComparison.Ordinal)).IsVisible);

    private static string Message(BarStage stage) => stage.See(c => c.Windows.Single(w => w.Title.EndsWith("gesture", StringComparison.Ordinal)) is { IsVisible: true } window ? Look.All<TextBlock>(window).Single().Text : "");

    /// <summary>Also without the bar, and until the camera says that it is off: the engine closes it a moment after its own end.</summary>
    [Fact]
    public async Task The_light_is_on_for_as_long_as_the_camera_is()
    {
        await using var stage = new BarStage(new BarWishes { AppName = AppInfo.Name, IsShown = false, Phase = BarPhase.Running });
        stage.Connect();
        Assert.False(IsLit(stage));
        stage.Bar.Post(Camera(true));
        Assert.True(IsLit(stage));
        Assert.False(stage.Bar.IsShown);
        var at = stage.See(c => ((OnTopWindow)c.Windows.Single(w => w.Title.EndsWith("camera", StringComparison.Ordinal))).OnScreen);
        var room = MainScreen.Now.Room;
        Assert.Equal((room.Width - 44, 32), (at.Right, at.Top), new Close());

        stage.Bar.Connect(null);
        Assert.True(IsLit(stage));
        stage.Bar.Post(Camera(false));
        Assert.False(IsLit(stage));
        // The next engine starts without it.
        stage.Connect();
        Assert.False(IsLit(stage));
    }

    [Fact]
    public async Task A_click_on_it_offers_to_turn_the_camera_off()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Bar.Post(Camera(true));
        Assert.Equal(["Camera on"], Buttons());
        Click("Camera on");
        Assert.Equal(["Camera on", "Turn the camera off"], Buttons());
        Click("Camera on");
        Assert.Equal(["Camera on"], Buttons()); // not now
        Assert.Empty(stage.Asked);
        Click("Camera on");
        Click("Turn the camera off");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["camera off"]));
        // It is on until it is really off.
        Assert.True(IsLit(stage));
        Assert.Equal([], stage.See(c => Look.All<UIElement>(c.Windows.Single(w => w.Title.EndsWith("camera", StringComparison.Ordinal))).Where(e => e.Focusable).Select(e => e.GetType().Name).ToList()));

        List<string> Buttons() => stage.See(c => Look.All<Button>(c.Windows.Single(w => w.Title.EndsWith("camera", StringComparison.Ordinal))).Select(Hands.NameOf).ToList());
        void Click(string name) => stage.See(c =>
        {
            Look.All<Button>(c.Windows.Single(w => w.Title.EndsWith("camera", StringComparison.Ordinal))).Single(b => Hands.NameOf(b) == name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            c.Window.UpdateLayout();
            return 0;
        });
    }

    [Fact]
    public async Task A_gesture_that_did_something_says_so_for_a_second()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Bar.Post(new GestureDid(MonoClock.Now, "finger_wag", "scroll_down"));
        Assert.Equal("Scrolling down", Message(stage));
        // One at a time: the newest.
        stage.Bar.Post(new InFront(MonoClock.Now, "Notepad"));
        stage.Bar.Post(new GestureDid(MonoClock.Now, "three_finger_swipe", "next_app"));
        Assert.Equal("Next app", Message(stage)); // which one is only known when it is in front
        stage.Bar.Post(new InFront(MonoClock.Now, "Mail"));
        Assert.Equal("Next app: Mail", Message(stage));
        stage.Bar.Post(new GestureDid(MonoClock.Now, "thumbs_up", "volume_up"));
        stage.Bar.Post(new Did(MonoClock.Now, 5, DidKind.Volume, "Volume is 60%"));
        Assert.Equal("Volume 60%", Message(stage));
        // A click goes through it to the app below.
        Assert.True(stage.See(c => c.Windows.Single(w => w.Title.EndsWith("gesture", StringComparison.Ordinal)) is var w && (GetWindowLongPtrW(new WindowInteropHelper(w).Handle, -20) & 0x20) != 0));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await BarStage.Until(() => Message(stage).Length == 0);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 2500);
    }

    /// <summary>"Click this", and nothing is there: Krish thought that nobody was listening (24 Dec 2026). The bar can be hidden, and he looks at the pointer.</summary>
    [Fact]
    public async Task Nothing_to_click_is_said_next_to_the_pointer_also_without_the_bar()
    {
        const string words = "Nothing to click here. Say “click here” to click this spot.";
        await using var stage = new BarStage(new BarWishes { AppName = AppInfo.Name, IsShown = false, Phase = BarPhase.Running });
        stage.Connect();
        var screen = MainScreen.Now;
        foreach (var (x, y) in ((double, double)[])[(0.5, 0.4), (0.01, 0.01), (0.99, 0.99), (0.5, 0.99)])
        {
            var at = screen.ToPixels(new Point(screen.Room.Width * x, screen.Room.Height * y));
            stage.Bar.Post(new SmallNote(MonoClock.Now, SmallNoteKind.NothingToClick) { At = at });
            Assert.Equal(words, Message(stage));
            var place = Place();
            var pointer = screen.FromPixels(at.X, at.Y, 0, 0).TopLeft;
            Assert.True(new Rect(screen.Room).Contains(place), $"{place} at {pointer}");
            Assert.False(place.Contains(pointer));
            Assert.InRange(Math.Max(pointer.Y - place.Bottom, place.Top - pointer.Y), 20, 40);
            Assert.InRange(pointer.X, place.Left - 20, place.Right + 20);
        }
        Assert.False(stage.Bar.IsShown);
        // It takes neither the click that he may make now, nor the keyboard.
        Assert.True(stage.See(c => c.Windows.Single(w => w.Title.EndsWith("gesture", StringComparison.Ordinal)) is var w && (GetWindowLongPtrW(new WindowInteropHelper(w).Handle, -20) & 0x08000020) == 0x08000020));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await BarStage.Until(() => Message(stage).Length == 0);
        Assert.InRange(watch.ElapsedMilliseconds, 2000, 5000);

        // What a gesture does comes where it always does, and at once.
        stage.Bar.Post(new SmallNote(MonoClock.Now, SmallNoteKind.NothingToClick) { At = screen.ToPixels(new Point(screen.Room.Width / 2, 200)) });
        stage.Bar.Post(new GestureDid(MonoClock.Now, "finger_wag", "scroll_down"));
        Assert.Equal("Scrolling down", Message(stage));
        Assert.True(Place().Top > screen.Room.Height / 2);
        // On another screen, or when nobody knows where the pointer is, too.
        stage.Bar.Post(new SmallNote(MonoClock.Now, SmallNoteKind.NothingToClick) { At = (-5000, 200) });
        Assert.Equal(words, Message(stage));
        Assert.True(Place().Top > screen.Room.Height / 2);

        Rect Place() => stage.See(c => ((OnTopWindow)c.Windows.Single(w => w.Title.EndsWith("gesture", StringComparison.Ordinal))).OnScreen);
    }

    /// <summary>The user looks for it on the page "Change gestures", so it has the name that it has there.</summary>
    [Fact]
    public async Task A_gesture_that_is_off_is_called_as_on_its_page()
    {
        await using (var stage = new BarStage(new BarWishes { AppName = AppInfo.Name, IsShown = false, Phase = BarPhase.Running }))
        {
            stage.Connect();
            stage.Bar.Post(new SmallNote(MonoClock.Now, SmallNoteKind.GestureIsOff, "two_fingers"));
            Assert.Equal("Two fingers is off. Turn it on in Change gestures.", Message(stage));
            await BarStage.Until(() => stage.Said.Contains("Two fingers is off. Turn it on in Change gestures."));
        }
        Wpf.Run(() =>
        {
            foreach (var gesture in new ViewModels.GestureSwitches().All)
            {
                var words = GestureWords.Of(new SmallNote(default, SmallNoteKind.GestureIsOff, gesture.Id));
                Assert.Equal($"{gesture.Name} is off. Turn it on in Change gestures.", words.Text);
                Assert.True(Wpf.App.TryFindResource(words.Icon) is not null, words.Icon);
            }
            Assert.NotNull(Wpf.App.TryFindResource(GestureWords.Of(new SmallNote(default, SmallNoteKind.NothingToClick)).Icon));
        });
        Assert.Contains("One finger scrolls", new ViewModels.GestureSwitches(isReal: true).All.Single(g => g.Id == "two_fingers").Does);
    }

    /// <summary>27 Dec 2026: six times raised eyebrows did nothing, and nothing said why. Now it is on the bar, and near the pointer's place of the gestures.</summary>
    [Fact]
    public async Task What_held_a_gesture_back_is_on_the_bar()
    {
        await using (var stage = new BarStage(new BarWishes { AppName = AppInfo.Name, IsShown = true, Phase = BarPhase.Running }))
        {
            stage.Connect();
            stage.Bar.Post(new SmallNote(MonoClock.Now, SmallNoteKind.GestureHeld, "raise_eyebrows") { HeldBy = "user_input" });
            Assert.Equal("No click: you just used the mouse or a key. Wait a second, and do it again.", Message(stage));
            var look = stage.See(c => BarTable.Look(c.State, c.Facts));
            Assert.Equal(("No click: you just used the mouse or a key", "Wait a second, and do it again"), (look.Title, look.Small));
        }
        Assert.Equal(("The pointer is at the edge", "Look at the middle of the screen and say “recenter”"), GestureWords.Held(new SmallNote(default, SmallNoteKind.PointerStuck)) is var stuck ? (stuck.Title, stuck.Small) : default);
        // Each reason that the lane can give has words of its own.
        string[] reasons = [.. Enum.GetValues<Assistant.Contracts.GestureSuppressed>().Except([Assistant.Contracts.GestureSuppressed.GesturesOff, Assistant.Contracts.GestureSuppressed.NoFace, Assistant.Contracts.GestureSuppressed.TwoFaces,
            Assistant.Contracts.GestureSuppressed.Refractory, Assistant.Contracts.GestureSuppressed.NoHand, Assistant.Contracts.GestureSuppressed.RiskyQuestion, Assistant.Contracts.GestureSuppressed.NoQuestion]).Select(Assistant.Contracts.ContractEnum.ToWire)];
        Assert.Equal(reasons.Length, reasons.Select(r => GestureWords.Held(new SmallNote(default, SmallNoteKind.GestureHeld, "raise_eyebrows") { HeldBy = r }).Title).Distinct().Count());
        Assert.DoesNotContain(reasons, r => GestureWords.Held(new SmallNote(default, SmallNoteKind.GestureHeld, "raise_eyebrows") { HeldBy = r }).Title == "That gesture did nothing");
    }

    /// <summary>All that the engine can say has words and a picture.</summary>
    [Fact]
    public void Every_gesture_has_words_and_a_picture() => Wpf.Run(() =>
    {
        string[] actions =
        [
            .. Enum.GetValues<Assistant.Vision.FaceAction>().Where(a => a != Assistant.Vision.FaceAction.TogglePointer).Select(Assistant.Vision.FaceGestureDef.Wire), "pointer_on", "pointer_paused",
            .. Enum.GetValues<Assistant.Vision.TouchpadAction>().Select(Assistant.Vision.TouchpadEvent.Wire), "yes", "no", "not_enough", "stop", "click", "drag_start", "drag_end", "scroll_end", "scroll_stopped",
        ];
        string[] gestures = ["smile", "raise_eyebrows", "double_blink", "open_mouth", "tilt_left", "tilt_right", "mouth_left", "mouth_right", "pinch", "dwell", "thumbs_up", "finger_wag"];
        foreach (var action in actions)
            foreach (var gesture in gestures)
            {
                var words = GestureWords.Of(new GestureDid(default, gesture, action));
                Assert.True(words is { Text.Length: > 2 } or { Text: "No" }, action);
                Assert.True(Wpf.App.TryFindResource(words!.Icon) is not null, words.Icon);
            }
        Assert.Null(GestureWords.Of(new GestureDid(default, "smile", "something_new")));
    });

    private sealed class Close : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) a, (double, double) b) => Math.Abs(a.Item1 - b.Item1) < 1.5 && Math.Abs(a.Item2 - b.Item2) < 1.5;
        public int GetHashCode((double, double) value) => 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern long GetWindowLongPtrW(nint window, int which);
}
