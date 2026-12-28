using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Assistant.App.Engine;
using Assistant.Bar;
using Assistant.Theme;
using Assistant.Voice;
using VoicePc;
using VoicePc.Execution;
using VoicePc.Speech;

namespace Assistant.App.Tests;

/// <summary>Stage 6, step 1: the app's own status bar has its place: a thread of its own, one bar for as long as the app runs, and never the keyboard.</summary>
public class OwnBarTests
{
    [Fact]
    public async Task Hiding_and_showing_keep_the_same_bar_with_its_history_and_sounds()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Command("open notepad", "Open Notepad");
        var window = stage.See(c => c.Window.Handle);
        Assert.Equal(("Open Notepad", BarSign.Success), (stage.Look.Title, stage.Look.Sign));

        stage.Bar.Show(false);
        Assert.False(stage.Bar.IsShown);
        Assert.False(stage.See(c => c.Window.IsVisible));
        // Hidden, it goes on: it hears, plays its sounds and speaks to a screen reader.
        var (played, said) = (stage.Played, stage.Said.Count);
        stage.Command("click cent", "Click Cent", PlanOutcome.Failed, "Click Cent: not found");
        stage.See(c => 0);
        Assert.Equal(played + 1, stage.Played);
        Assert.Contains("Click Cent: not found", stage.Said.Skip(said));

        stage.Bar.Show(true);
        Assert.Equal((window, true), stage.See(c => (c.Window.Handle, c.Window.IsVisible)));
        Assert.Equal(["click cent", "open notepad"], stage.See(c => c.Facts.Lines.Select(h => h.Words).ToList()));
        stage.Bar.Change(w => w with { Sounds = false });
        stage.Command("click dent", "Click Dent", PlanOutcome.Failed, "Click Dent: not found");
        stage.See(c => 0);
        Assert.Equal(played + 1, stage.Played);
    }

    /// <summary>28 Dec 2026: it said "Working on it" for six seconds after every sound without words, and after words that nobody acts on.</summary>
    [Theory]
    [InlineData("", "One moment")]
    [InlineData("It is twenty degrees", "Heard “It is twenty degrees”")]
    public async Task When_nothing_comes_of_what_it_heard_it_is_ready_again_at_once(string words, string small)
    {
        await using var stage = new BarStage();
        var feed = new BarFeed(new Assistant.Speech.VoicePc.AppClock(TimeSpan.Zero));
        feed.Published += stage.Bar.Post;
        stage.Connect();
        var ready = stage.Look;
        Assert.Equal("Ready", ready.Title);
        BarCardTests.Final(stage, 7, words);
        Assert.Equal(("Working on it", small), (stage.Look.Title, stage.Look.Small));

        feed.NothingCame(7);
        Assert.Equal(ready, stage.Look);
        Assert.Empty(stage.See(c => c.Facts.Lines));
        // What a gesture does next has nothing to do with those words.
        stage.Bar.Post(new PlanQueued(MonoClock.Now, 90, 0, [new PlanStepInfo(0, StepKind.Command, "Scroll down", "scroll")], false));
        stage.Bar.Post(new StepStarted(MonoClock.Now, 90, 0));
        Assert.Equal(ready, stage.Look);

        // Hands-free, where every sound in the room is heard, it goes on listening.
        stage.Hold(false, handsFree: true);
        BarCardTests.Final(stage, 8, words);
        Assert.Equal("Working on it", stage.Look.Title);
        feed.NothingCame(8);
        Assert.Equal("Listening", stage.Look.Title);
    }

    /// <summary>With the graphics card Windows kept up to 250 MB for these small windows (25 Dec 2026).</summary>
    [Fact]
    public async Task Its_windows_are_drawn_without_the_graphics_card()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Bar.Post(new Asks(MonoClock.Now, 5, 5, AskWhy.Risky, "Click Send", TimeSpan.FromSeconds(10)) { Button = "Send" });
        var modes = stage.See(c => c.Windows.Select(w => (PresentationSource.FromVisual(w) as HwndSource)?.CompositionTarget?.RenderMode).Where(m => m is not null).ToList());
        Assert.True(modes.Count >= 3, $"{modes.Count}");
        Assert.All(modes, m => Assert.Equal(RenderMode.SoftwareOnly, m));
    }

    [Fact]
    public async Task A_new_start_of_voice_control_keeps_the_history_and_nothing_else()
    {
        await using var stage = new BarStage(new BarWishes { AppName = AppInfo.Name, IsShown = true, Phase = BarPhase.Starting });
        Assert.Equal(("Starting", "This takes a few seconds", BarSign.Working), (stage.Look.Title, stage.Look.Small, stage.Look.Sign));
        stage.Bar.Change(w => w with { Phase = BarPhase.Running });
        stage.Connect();
        Assert.Equal(("Ready", "Hold Right Shift and speak. Tap it twice for hands-free"), (stage.Look.Title, stage.Look.Small));
        stage.Command("open notepad", "Open Notepad");
        stage.Mode(RecognitionMode.Dictation);
        Assert.Equal(BarChip.Dictation, stage.Look.Chip);

        stage.Bar.Connect(null);
        stage.Bar.Change(w => w with { Phase = BarPhase.Starting });
        Assert.Equal("Starting", stage.Look.Title);
        stage.Bar.Change(w => w with { Phase = BarPhase.Running });
        stage.Bar.Connect(stage.Buttons with { TalkKey = "Right Ctrl" });
        stage.Bar.Post(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Capturing, "Mic", null, null)));
        Assert.Equal(("Ready", "Hold Right Ctrl and speak. Tap it twice for hands-free", BarChip.Commands), (stage.Look.Title, stage.Look.Small, stage.Look.Chip));
        Assert.Equal(["open notepad"], stage.See(c => c.Facts.Lines.Select(h => h.Words).ToList()));

        stage.Bar.Change(w => w with { Phase = BarPhase.Stopped, Why = "There was an error." });
        Assert.Equal(("Voice control has stopped", "There was an error.", BarChip.Off), (stage.Look.Title, stage.Look.Small, stage.Look.Chip));
        stage.Press("Try again");
        await BarStage.Until(() => stage.Asked.Contains("TryAgain"));
    }

    [Fact]
    public async Task Its_buttons_do_what_they_say()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Press("Turn hands-free on");
        await BarStage.Until(() => stage.Asked.Contains("hands-free"));
        stage.Mode(RecognitionMode.Command);
        stage.Press("Commands");
        await BarStage.Until(() => stage.Asked.Contains("mode: DictationMode"));
        stage.Mode(RecognitionMode.Sleep);
        Assert.Equal(("Asleep", BarChip.Asleep), (stage.Look.Title, stage.Look.Chip));
        stage.Press("Wake up");
        await BarStage.Until(() => stage.Asked.Contains("mode: Wake"));
        // Its three buttons at the right are there while the mouse is over it.
        Assert.False(stage.See(c => c.View.CloseButton.IsVisible));
        stage.Hover();
        stage.Press("Hide the bar");
        await BarStage.Until(() => stage.Asked.Contains("hidden by the user"));
        Assert.False(stage.Bar.IsShown);
    }

    /// <summary>Two windows: the bar, which takes clicks and never the keyboard, and its shadow, which every click goes through.</summary>
    [Fact]
    public async Task It_never_takes_the_keyboard_and_lets_clicks_beside_it_through()
    {
        await using var stage = new BarStage();
        stage.Connect();
        foreach (var (window, through) in stage.See(c => c.Window.Handles.Select((h, i) => (h, i == 1)).Append((new WindowInteropHelper(c.Windows[1]).Handle, true)).ToList()))
        {
            var style = GetWindowLongPtrW(window, -20);
            Assert.Equal(0x08000000L | 0x80, style & (0x08000000L | 0x80 | 0x40000)); // never active, not in Alt+Tab, not in the taskbar
            Assert.Equal(through, (style & 0x20) != 0);
            Assert.Equal(3, stage.See(_ => (int)Hands.SendMessage(window, 0x21, 0, 0))); // a click doesn't make it the active one
        }
        // Nothing on it can have the keyboard, and only what is drawn is there for the mouse.
        Assert.Equal([], stage.See(c => Look.All<UIElement>(c.View).Where(e => e.Focusable).Select(e => e.GetType().Name).ToList()));
        var (bar, picture) = stage.See(c => (Look.Bounds(c.View, c.Window), Picture(c.Window)));
        Assert.Equal(new Rect(0, 0, 560, 64), bar);
        Assert.Equal(0, Alpha(picture, 1, 1));
        Assert.Equal(0, Alpha(picture, 558, 62));
        Assert.True(Alpha(picture, 280, 4) > 200);
    }

    [Fact]
    public async Task It_is_in_the_middle_at_the_top_also_after_the_screen_has_changed()
    {
        var look = MainScreen.Look;
        try
        {
            MainScreen.Look = () => new MainScreen(0, 0, 1440, 900, 1);
            await using var stage = new BarStage();
            stage.Connect();
            Assert.Equal(new Rect(440, 12, 560, 64), stage.See(c => c.Window.OnScreen));
            stage.Bar.Change(w => w with { AtBottom = true });
            Assert.Equal(new Rect(440, 824, 560, 64), stage.See(c => c.Window.OnScreen));
            stage.Bar.Change(w => w with { AtBottom = false });
            // Another main screen, at 150% and with the taskbar at the left.
            MainScreen.Look = () => new MainScreen(100, 0, 2820, 1800, 1.5);
            var window = stage.See(c => c.Window.Handle);
            Hands.SendMessage(window, 0x7E, 0, 0);
            await BarStage.Until(() => stage.See(c => c.Window.OnScreen) == new Rect(660, 12, 560, 64));
            Assert.True(GetWindowRect(window, out var place));
            Assert.Equal((100 + 990, 18), (place.Left, place.Top));
        }
        finally
        {
            MainScreen.Look = look;
        }
    }

    [Fact]
    public async Task It_follows_the_colours_of_the_app()
    {
        await using var stage = new BarStage();
        stage.Connect();
        var light = Title();
        stage.Bar.Change(w => w with { Appearance = Appearance.Dark });
        var dark = Title();
        Assert.Equal(((SolidColorBrush)ThemeManager.Load(ColorSet.Light)["Brush.Text.Primary"]).Color, light);
        Assert.Equal(((SolidColorBrush)ThemeManager.Load(ColorSet.Dark)["Brush.Text.Primary"]).Color, dark);

        Color Title() => stage.See(c => ((SolidColorBrush)c.View.TitleText.Foreground).Color);
    }

    /// <summary>What comes to it never waits, also while it hangs; then there is another bar with the state of that moment.</summary>
    [Fact]
    public async Task A_bar_that_hangs_holds_up_nothing_and_another_one_comes()
    {
        await using var stage = new BarStage(every: TimeSpan.FromMilliseconds(100));
        stage.Connect();
        stage.Command("open notepad", "Open Notepad");
        stage.Mode(RecognitionMode.Dictation);
        var first = stage.See(c => c);
        using var free = new ManualResetEventSlim();
        _ = first.View.Dispatcher.InvokeAsync(free.Wait);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20_000; i++) stage.Bar.Post(new InputLevel(MonoClock.Now, -30, -60, true, true));
        stage.Hold(true);
        Assert.True(watch.ElapsedMilliseconds < 500, $"{watch.ElapsedMilliseconds} ms");
        await BarStage.Until(() => stage.Asked.Contains("The bar did not answer"));
        var second = stage.See(c => c);
        Assert.NotSame(first, second);
        Assert.Equal((BarChip.Dictation, true, "open notepad"), stage.See(c => (c.View.Look!.Chip, c.Window.IsVisible, c.Facts.Lines.Single().Words)));
        // The first one was only slow: it goes when it can, and takes nothing with it.
        free.Set();
        await BarStage.Until(() => first.View.Dispatcher.HasShutdownFinished);
        stage.Hold(false);
        Assert.Equal("Ready", stage.Look.Title);
    }

    [Fact]
    public async Task A_bar_with_errors_comes_back_three_times_and_then_says_so()
    {
        await using var stage = new BarStage();
        stage.Connect();
        for (var i = 0; i <= StatusBar.Tries; i++) await BarStage.BreakAsync(stage.Bar);
        await BarStage.Until(() => stage.Asked.Contains("failed"));
        Assert.Equal(StatusBar.Tries + 1, stage.Asked.Count(a => a == "The bar had an error"));
        Assert.False(stage.Bar.IsShown);
        stage.Hold(true); // nobody is there, and nothing goes wrong
        stage.Bar.Show(true);
        Assert.True(stage.Bar.IsShown);
        Assert.Equal("Ready", stage.Look.Title.Replace("Listening", "Ready"));
    }

    /// <summary>The app with a made-up engine: the bar is there before it, stays between two of them, and what the user does with it is what the settings say.</summary>
    [Fact]
    public async Task The_app_joins_it_with_the_engine()
    {
        Wpf.Run(() => { });
        BarThread.Before = Wpf.MoveToHiddenDesktop;
        var feed = new BarFeed(new Assistant.Speech.VoicePc.AppClock(TimeSpan.Zero));
        var pressed = new List<string>();
        var own = new OwnBar(new Assistant.App.Saved.AppSettings { Appearance = Appearance.Light });
        var start = new TaskCompletionSource();
        var voice = new RealVoice((_, print) =>
        {
            VoiceEngine engine = null!;
            return engine = new VoiceEngine(new VoiceOptions(), new EngineHost { Print = print, Bar = own }, async (_, started, _) =>
            {
                await start.Task;
                await engine.UseBarAsync(started.Add("bar", new HostBarKeeper(feed, engine, engine.Host.Bar!, new HostBarButtons
                {
                    TalkKey = "Right Shift", FollowsFocus = false, HandsFree = () => pressed.Add("hands-free"), Mode = _ => { }, Stop = () => { }, Undo = () => { }, Answer = (_, _) => { }, TypeIt = _ => { }, AskAgain = _ => { }, CameraOff = () => { }, Help = _ => [], PlaysSound = _ => true,
                })));
                return null;
            });
        }, new VoiceSettings()) { Bar = own };
        try
        {
            voice.Start();
            Assert.True(voice.Now.IsBarShown || own.IsShown);
            start.SetResult();
            await BarStage.Until(() => voice.Now is { State: VoiceState.Ready, IsBarShown: true });
            // Hidden by the user: also what the settings are told.
            voice.ShowBar(false);
            Assert.False(own.IsShown);
            await BarStage.Until(() => !voice.Now.IsBarShown);
            // A question brings it back.
            feed.Warn(1, "Something is wrong.");
            Assert.True(own.IsShown);
            await BarStage.Until(() => voice.Now.IsBarShown);
            // What it can't do is said, and "show the bar" tries again.
            var bar = (StatusBar)typeof(OwnBar).GetField("_bar", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(own)!;
            for (var i = 0; i <= StatusBar.Tries; i++) await BarStage.BreakAsync(bar);
            await BarStage.Until(() => voice.Now is { HasBarFailed: true, IsBarShown: false });
            voice.ShowBar(true);
            Assert.True(own.IsShown);
            await BarStage.Until(() => voice.Now is { HasBarFailed: false, IsBarShown: true });
        }
        finally
        {
            await voice.StopAsync();
            BarThread.Before = null;
        }
        Assert.False(own.IsShown);
    }

    private static System.Windows.Media.Imaging.BitmapSource Picture(Window window)
    {
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(560, 64, 96, 96, PixelFormats.Pbgra32);
        picture.Render((Visual)window.Content);
        picture.Freeze();
        return picture;
    }

    private static int Alpha(System.Windows.Media.Imaging.BitmapSource picture, int x, int y)
    {
        var pixel = new byte[4];
        picture.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[3];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern long GetWindowLongPtrW(nint window, int which);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Box place);
}
