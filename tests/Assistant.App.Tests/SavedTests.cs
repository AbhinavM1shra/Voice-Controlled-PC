using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.Theme;
using Assistant.Voice;
using static Assistant.App.Tests.VoiceTests;

namespace Assistant.App.Tests;

/// <summary>Stage 3, step 4: settings are saved, loaded and used. The files are in a folder of their own, never the user's.</summary>
public sealed class SavedTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    private string PathOf(string name) => Path.Combine(_folder, name);

    private string File_ => PathOf("settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly AppSettings Others = new()
    {
        Appearance = Appearance.Dark,
        Voice = new VoiceSettings(HandsFree: true, IgnoreOthers: false, LongerRequests: false, FaceAndHands: true, IsBarShown: false)
        {
            Microphone = new MicrophoneChoice("{0.0.1.00000000}.{7}", "Headset (₹ Müller)"),
            TalkKey = "F9",
            Sounds = false,
            TidyDocuments = false,
            TidyEditors = true,
            IndianNumbers = true,
            LearnCorrections = false,
            StartsInTextBoxes = true,
        },
        Window = new WindowPlace(-1200, 40, 1500, 900, 150, true),
        KnowsTheIcon = true,
        BarAtBottom = true,
        ShowsWords = true,
        MarksUnsure = true,
        Updates = new UpdateWishes(ByThemselves: false, EveryHours: 168, Early: true, MayAsk: false, AsksWhenMetered: false),
        AsksBigDownloads = false,
    };

    // ---- The file -------------------------------------------------------------------------------

    [Fact]
    public async Task What_is_saved_is_there_the_next_time()
    {
        var file = SettingsFile.Open(Path.Combine(_folder, "new", "settings.json")); // the folder is not there yet either
        Assert.Equal((new AppSettings(), null), (file.Start, file.Problem));
        Assert.False(file.Start.Voice.StartsInTextBoxes); // the user asks for it
        file.Save(Others with { KnowsTheIcon = false });
        file.Save(Others);
        await file.Saved;
        Assert.Null(file.Problem);
        Assert.Equal(Others, SettingsFile.Open(Path.Combine(_folder, "new", "settings.json")).Start);
        // Nothing is left of the way it was written, and it is text that a person can read.
        Assert.Equal(["settings.json"], Directory.EnumerateFiles(Path.Combine(_folder, "new")).Select(Path.GetFileName));
        Assert.Contains("\n  \"version\": 2", File.ReadAllText(Path.Combine(_folder, "new", "settings.json")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0")]
    [InlineData("{ \"version\": 1, \"appear")]
    [InlineData("[1, 2]")]
    [InlineData("{ \"handsFree\": true, \"handsFree\": false }")]
    public async Task A_file_that_can_not_be_read_is_kept_and_everything_is_as_at_first(string text)
    {
        File.WriteAllText(File_, text);
        File.WriteAllText(PathOf("settings.broken.json"), "one from before");
        var file = SettingsFile.Open(File_);
        Assert.Equal(new AppSettings(), file.Start);
        Assert.Contains("settings.broken.json", file.Problem);
        Assert.Equal(text, File.ReadAllText(PathOf("settings.broken.json")));

        file.Save(Others);
        await file.Saved;
        Assert.Equal(Others, SettingsFile.Open(File_).Start);
        Assert.NotNull(file.Problem); // it is still true for this start
    }

    [Fact]
    public async Task What_a_newer_version_has_written_stays_in_the_file()
    {
        File.WriteAllText(File_, """{ "version": 7, "handsFree": true, "appearance": "Sepia", "newKey": "F9", "window": { "x": 5, "screen": "left" }, "longerRequests": "often" }""");
        var file = SettingsFile.Open(File_);
        Assert.Null(file.Problem);
        // What it knows, and its own first values for what makes no sense to it.
        Assert.Equal(new AppSettings { Voice = new VoiceSettings(HandsFree: true) }, file.Start);
        file.Save(file.Start with { Appearance = Appearance.Light, Window = Others.Window });
        await file.Saved;
        var all = JsonNode.Parse(File.ReadAllText(File_))!;
        Assert.Equal((7, "F9", "Light", "left", -1200), ((int)all["version"]!, (string)all["newKey"]!, (string)all["appearance"]!, (string)all["window"]!["screen"]!, (int)all["window"]!["x"]!));
    }

    /// <summary>For whoever goes back to an older app: its file is still there as it was.</summary>
    [Theory]
    [InlineData("""{ "version": 1, "handsFree": true, "steadiness": 40 }""")]
    [InlineData("""{ "handsFree": true, "steadiness": 40 }""")] // the very first ones had no number
    public async Task A_file_of_an_older_app_is_copied_before_it_is_changed(string old)
    {
        File.WriteAllText(File_, old);
        var copy = Path.Combine(_folder, "settings.v1.json");
        var file = SettingsFile.Open(File_);
        Assert.Equal((true, 40), (file.Start.Voice.HandsFree, file.Start.Voice.Steadiness));
        Assert.False(File.Exists(copy)); // nothing was changed yet
        file.Save(file.Start with { KnowsTheIcon = true });
        await file.Saved;
        file.Save(file.Start with { KeepsActivity = true });
        await file.Saved;
        Assert.Equal(old, File.ReadAllText(copy));
        Assert.Equal(2, (int)JsonNode.Parse(File.ReadAllText(File_))!["version"]!);
        // A file of this version has nothing to keep, and a copy that is there stays.
        File.WriteAllText(copy, "mine");
        file = SettingsFile.Open(File_);
        file.Save(Others);
        await file.Saved;
        Assert.Equal("mine", File.ReadAllText(copy));
        Assert.Equal(2, Directory.EnumerateFiles(_folder).Count());
    }

    [Fact]
    public async Task A_good_file_that_can_not_be_opened_is_not_written_over()
    {
        File.WriteAllText(File_, """{ "version": 1, "handsFree": true }""");
        SettingsFile file;
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None)) file = SettingsFile.Open(File_);
        Assert.Contains("not saved", file.Problem);
        file.Save(Others);
        await file.Saved;
        Assert.Contains("\"handsFree\": true }", File.ReadAllText(File_));
    }

    /// <summary>Such as a backup, just when it is saved.</summary>
    [Fact]
    public async Task Another_program_may_have_it_open_for_a_moment()
    {
        var file = SettingsFile.Open(File_);
        file.Save(Others);
        await file.Saved;
        var other = new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.Read);
        file.Save(Others with { KnowsTheIcon = false });
        await Task.Delay(60);
        other.Dispose();
        await file.Saved;
        Assert.Null(file.Problem);
        Assert.False(SettingsFile.Open(File_).Start.KnowsTheIcon);
    }

    [Fact]
    public async Task When_it_can_not_be_saved_it_says_so_until_it_can()
    {
        var file = SettingsFile.Open(File_);
        file.Save(Others);
        await file.Saved;
        var news = 0;
        file.Changed += () => news++;
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            file.Save(Others with { KnowsTheIcon = false });
            await file.Saved;
            Assert.StartsWith("Your settings could not be saved.", file.Problem);
        }
        file.Save(Others with { KnowsTheIcon = false });
        await file.Saved;
        Assert.Equal((null, 2), (file.Problem, news));
        Assert.False(SettingsFile.Open(File_).Start.KnowsTheIcon);
    }

    // ---- The window -----------------------------------------------------------------------------

    [Theory]
    [InlineData(100, 50, 1000, 700, 100, 100, 50, 1000, 700)] // as it was
    [InlineData(-1500, 200, 1000, 700, 100, 0, 200, 1000, 700)] // the screen on the left is gone
    [InlineData(1800, 900, 1000, 700, 100, 920, 340, 1000, 700)] // over the corner
    [InlineData(0, 0, 3000, 2000, 100, 0, 0, 1920, 1040)] // from a larger screen
    [InlineData(0, 0, 2000, 1400, 200, 0, 0, 1000, 700)] // the same window on a screen with half the pixels
    [InlineData(10, 10, 200, 100, 100, 10, 10, 960, 640)] // never too small to use
    public void The_window_is_always_whole_on_the_screen(int x, int y, int width, int height, int percent, int left, int top, int wide, int high) =>
        Assert.Equal(new Int32Rect(left, top, wide, high), new WindowPlace(x, y, width, height, percent, false).Fit(new Int32Rect(0, 0, 1920, 1040), 100, new Size(960, 640)));

    // ---- What they do ---------------------------------------------------------------------------

    [Fact]
    public async Task A_change_on_a_page_is_saved_and_goes_to_the_engine()
    {
        var file = SettingsFile.Open(File_);
        var voice = new FakeVoice(VoiceState.Ready);
        Wpf.Run(() =>
        {
            var live = new LiveSettings(file, voice);
            try
            {
                using var stage = new Stage(new MainView("settings/04-general", new PretendApp(), voice, live), 1280, 800);
                Named<CheckBox>(stage, "Hands-free").IsChecked = true;
                Named<CheckBox>(stage, "Ignore other people’s voices").IsChecked = false;
                Look.All<RadioButton>(stage.View).Single(b => Equals(b.Content, "Dark")).IsChecked = true;
                Assert.Equal(ColorSet.Dark, Wpf.App.Theme.Current);
                ((MainView)stage.View).Shell.Open("settings/03-features");
                stage.View.UpdateLayout();
                Named<CheckBox>(stage, "Longer requests").IsChecked = false;
                Named<CheckBox>(stage, "Face and hands").IsChecked = true;
                ((MainView)stage.View).Shell.Open("settings/05-dictation");
                stage.View.UpdateLayout();
                var styles = Look.All<RadioButton>(stage.View).Where(b => b.Content is "Tidy" or "Word for word").ToList();
                (styles[1].IsChecked, styles[2].IsChecked) = (true, true);
                Named<ComboBox>(stage, "Large numbers").SelectedIndex = 1;
                Named<CheckBox>(stage, "Learn names you correct").IsChecked = false;
                Assert.Equal("After you correct it the same way twice", Look.All<SettingsRow>(stage.View).Single(r => r.Title == "Learn names you correct").Help);
                Assert.DoesNotContain(Look.All<SettingsRow>(stage.View), r => r.Title == "Fix repeated mistakes for you" && r.IsVisible);
            }
            finally
            {
                Wpf.App.Theme.Appearance = Appearance.Light;
            }
        });
        await file.Saved;
        var set = new VoiceSettings(HandsFree: true, IgnoreOthers: false, LongerRequests: false, FaceAndHands: true) { TidyDocuments = false, TidyEditors = true, IndianNumbers = true, LearnCorrections = false };
        Assert.Equal(new AppSettings { Appearance = Appearance.Dark, Voice = set }, SettingsFile.Open(File_).Start);
        Assert.Equal(8, voice.Used.Count); // the colours are not the engine's
        Assert.Equal(set, voice.Used[^1]);
    }

    [Fact]
    public async Task What_the_engine_changes_is_saved_and_shown()
    {
        var file = SettingsFile.Open(File_);
        var voice = new FakeVoice();
        Wpf.Run(() =>
        {
            var live = new LiveSettings(file, voice);
            using var stage = new Stage(new MainView("settings/04-general", new PretendApp(), voice, live), 1280, 800);
            Say(voice.Now with { State = VoiceState.Ready, IsBarShown = true });
            // A double tap of the talk key.
            Say(voice.Now with { HandsFree = true });
            Assert.True(Named<CheckBox>(stage, "Hands-free").IsChecked);
            // The user turns it off here; other news comes before the engine has done it.
            Named<CheckBox>(stage, "Hands-free").IsChecked = false;
            Say(voice.Now with { State = VoiceState.CantHear });
            Assert.False(Named<CheckBox>(stage, "Hands-free").IsChecked);
            Say(voice.Now with { HandsFree = false });
            // The bar's own ✕.
            Say(voice.Now with { IsBarShown = false });
            Assert.Single(voice.Used); // the engine knows what it has done itself

            void Say(VoiceNow now)
            {
                voice.Now = now;
                Stage.Wait();
            }
        });
        await file.Saved;
        Assert.Equal(new VoiceSettings(IsBarShown: false), SettingsFile.Open(File_).Start.Voice);
    }

    [Fact]
    public async Task While_it_starts_again_the_setting_says_so_and_keeps_the_keyboard()
    {
        var file = SettingsFile.Open(File_);
        var voice = new FakeVoice(VoiceState.Ready);
        Wpf.Run(() =>
        {
            var live = new LiveSettings(file, voice);
            var window = new MainWindow(new MainView("settings/04-general", new PretendApp(), voice, live));
            Hands.InWindow(window, () =>
            {
                var row = Look.All<SettingsRow>(window.View).Single(r => r.Title == "Ignore other people’s voices");
                var toggle = Named<CheckBox>(window.View, row.Title);
                toggle.Focus();
                toggle.IsChecked = false;
                Say(voice.Now with { IsRestarting = true });
                Assert.Equal(("Starting again…", false), (row.Help, toggle.IsEnabled));
                Assert.Equal("Starting again…", AutomationProperties.GetHelpText(toggle));
                Say(voice.Now with { IsRestarting = false });
                Assert.Equal(("When you’re hands-free", true, true), (row.Help, toggle.IsEnabled, toggle.IsKeyboardFocused));

                // The next one does not start.
                toggle.IsChecked = true;
                Say(voice.Now with { IsRestarting = true });
                Say(voice.Now with { IsRestarting = false, WentBack = new WentBack(new VoiceSettings(IgnoreOthers: false), "The disk is full.") });
                Assert.Equal(("Voice control didn’t start with this on, so it’s off again. The disk is full.", false), (row.Help, toggle.IsChecked));
                Say(voice.Now with { HandsFree = true }); // other news doesn't take it away
                Assert.StartsWith("Voice control didn’t start", row.Help);
                // Another try does.
                toggle.IsChecked = true;
                Assert.Equal("When you’re hands-free", row.Help);
            });

            void Say(VoiceNow now)
            {
                voice.Now = now;
                Stage.Wait();
            }
        });
        await file.Saved;
        Assert.Equal([false, true, true], voice.Used.Select(u => u.IgnoreOthers));
    }

    [Fact]
    public void Home_says_when_the_settings_could_not_be_read()
    {
        File.WriteAllText(File_, "{");
        var file = SettingsFile.Open(File_);
        Wpf.Run(() =>
        {
            var voice = new FakeVoice(VoiceState.Ready);
            using var stage = new Stage(new MainView(MainView.Home, new PretendApp(), voice, new LiveSettings(file, voice)), 1280, 800);
            Assert.Equal(file.Problem, Look.All<Note>(stage.View).Single().Text);
            using var fine = new Stage(new MainView(), 1280, 800);
            Assert.Empty(Look.All<Note>(fine.View));
        });
    }

    // ---- Starting again -------------------------------------------------------------------------

    [Fact]
    public async Task Two_quick_changes_are_one_new_start()
    {
        var engines = new Engines();
        var voice = engines.Voice();
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        voice.Use(new VoiceSettings(IgnoreOthers: false));
        await Task.Delay(50);
        voice.Use(new VoiceSettings(IgnoreOthers: false, FaceAndHands: true));
        voice.Use(new VoiceSettings(IgnoreOthers: false, FaceAndHands: true, HandsFree: true)); // this one alone needs none
        await Until(() => engines.Made.Count == 2 && voice.Now is { State: VoiceState.Ready, IsRestarting: false });
        await Task.Delay(400);
        Assert.Equal([new VoiceSettings(), new VoiceSettings(IgnoreOthers: false, FaceAndHands: true, HandsFree: true)], engines.Made.Select(e => e.Settings));
        Assert.Equal([EngineState.Stopped, EngineState.Ready], engines.Made.Select(e => e.Engine.State));

        // Changed and changed back: nothing to do.
        voice.Use(new VoiceSettings(IgnoreOthers: true, FaceAndHands: true, HandsFree: true));
        voice.Use(new VoiceSettings(IgnoreOthers: false, FaceAndHands: true, HandsFree: true));
        await Task.Delay(500);
        Assert.Equal(2, engines.Made.Count);
        await voice.StopAsync();
    }

    [Fact]
    public async Task What_needs_no_new_start_is_done_at_once()
    {
        var engines = new Engines();
        var voice = engines.Voice();
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        voice.Use(new VoiceSettings(HandsFree: true, LongerRequests: false));
        await Until(() => voice.Now.HandsFree);
        Assert.False(engines.Made[0].Engine.LongerRequests);
        // The engine turns it off itself, and a new start for another reason keeps that.
        engines.Made[0].Engine.OnHandsFree(false);
        voice.Use(new VoiceSettings(LongerRequests: false, IgnoreOthers: false));
        await Until(() => engines.Made.Count == 2);
        Assert.Equal(new VoiceSettings(LongerRequests: false, IgnoreOthers: false), engines.Made[1].Settings);
        await voice.StopAsync();
    }

    [Fact]
    public async Task It_does_not_start_again_while_something_is_going_on()
    {
        var busy = true;
        var engines = new Engines();
        var voice = engines.Voice(() => busy);
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        engines.Made[0].Engine.OnMode(Contracts.Mode.Sleep);
        voice.Use(new VoiceSettings(IgnoreOthers: false));
        await Until(() => voice.Now.IsRestarting);
        await Task.Delay(700);
        Assert.Equal((1, EngineState.Ready), (engines.Made.Count, engines.Made[0].Engine.State));
        busy = false;
        await Until(() => engines.Made.Count == 2 && !voice.Now.IsRestarting);
        await voice.StopAsync();
        Assert.All(engines.Made, e => Assert.Equal(EngineState.Stopped, e.Engine.State));
    }

    [Fact]
    public async Task Quitting_while_it_waits_or_starts_again_ends_everything()
    {
        foreach (var busy in (bool[])[true, false])
        {
            var engines = new Engines { Slow = s => !s.IgnoreOthers };
            var voice = engines.Voice(() => busy);
            voice.Start();
            await Until(() => voice.Now.State == VoiceState.Ready);
            voice.Use(new VoiceSettings(IgnoreOthers: false));
            await Until(() => busy ? voice.Now.IsRestarting : engines.Made.Count == 2 && engines.Made[1].Engine.State == EngineState.Starting);
            await voice.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.All(engines.Made, e => Assert.Equal(EngineState.Stopped, e.Engine.State));
        }
    }

    [Fact]
    public async Task When_it_does_not_start_with_a_new_setting_the_old_one_comes_back()
    {
        var engines = new Engines { Fails = s => s.FaceAndHands };
        var voice = engines.Voice();
        var seen = new List<VoiceState>();
        voice.Changed += () => { lock (seen) seen.Add(voice.Now.State); };
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        voice.Use(new VoiceSettings(FaceAndHands: true, HandsFree: true));
        await Until(() => voice.Now is { WentBack: not null, IsRestarting: false });
        Assert.Equal(new WentBack(new VoiceSettings(HandsFree: true), "Voice control did not start. No camera."), voice.Now.WentBack);
        Assert.Equal((VoiceState.Ready, true), (voice.Now.State, voice.Now.HandsFree));
        Assert.Equal([false, true, false], engines.Made.Select(e => e.Settings.FaceAndHands));
        lock (seen) Assert.DoesNotContain(VoiceState.Failed, seen); // it is not what the user has to deal with
        await voice.StopAsync();
    }

    [Fact]
    public async Task When_the_first_start_fails_the_next_try_has_the_new_settings()
    {
        var engines = new Engines { Fails = s => s.FaceAndHands };
        var voice = engines.Voice(settings: new VoiceSettings(FaceAndHands: true));
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Failed);
        voice.Use(new VoiceSettings());
        await Task.Delay(400);
        Assert.Single(engines.Made);
        voice.TryAgain();
        await Until(() => voice.Now.State == VoiceState.Ready);
        await voice.StopAsync();
    }

    /// <summary>Every engine a <see cref="RealVoice"/> makes, and what it was made with.</summary>
    private sealed class Engines
    {
        public List<(VoiceSettings Settings, VoiceEngine Engine)> Made { get; } = [];

        public Func<VoiceSettings, bool> Fails { get; init; } = _ => false;

        public Func<VoiceSettings, bool> Slow { get; init; } = _ => false;

        public RealVoice Voice(Func<bool>? busy = null, VoiceSettings? settings = null) => new((s, print) =>
        {
            var engine = VoiceTests.Made(print, stop => Fails(s) ? throw new InvalidOperationException("No camera.") : Slow(s) ? Task.Delay(Timeout.Infinite, stop) : Task.CompletedTask);
            engine.SetHandsFree(s.HandsFree);
            engine.SetLongerRequests(s.LongerRequests);
            Made.Add((s, engine));
            return engine;
        }, settings ?? new VoiceSettings()) { Quiet = TimeSpan.FromMilliseconds(200), IsBusy = _ => busy?.Invoke() ?? false };
    }

    private static T Named<T>(Stage stage, string name) where T : Control => Named<T>(stage.View, name);

    private static T Named<T>(DependencyObject view, string name) where T : Control => Look.All<T>(view).Single(c => AutomationProperties.GetName(c) == name);
}
