using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;
using Assistant.Theme;
using Assistant.Voice;
using Assistant.Voice.Tests;
using static Assistant.App.Tests.Hands;
using Part = Assistant.Voice.Part;

namespace Assistant.App.Tests;

/// <summary>Part C, step 3: getting, removing and moving models on the page Features, on Home and in set-up. No question or window appears.</summary>
public sealed class ModelPagesTests() : PageTest("settings/03-features")
{
    private readonly List<string> _questions = [];

    /// <summary>Answers each question with yes, or with no.</summary>
    private void Answering(bool yes, Action work)
    {
        var show = Windows.ShowOnTop;
        Windows.ShowOnTop = window => InWindow(window, () =>
        {
            _questions.Add(Look.All<TextBlock>((DependencyObject)window.Content).First(t => t.Text.EndsWith('?')).Text);
            Click(Look.All<Button>((DependencyObject)window.Content).Single(b => yes ? b.Name == "Yes" : Equals(b.Content, "Cancel")));
        });
        try
        {
            work();
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
    }

    private static Button ButtonIn(Pages.SettingsPage page, string row) => Look.All<Button>(Row(page, row)).First();

    [Fact]
    public void A_model_is_got_paused_and_removed()
    {
        var models = new FakeModels();
        Page((page, _) =>
        {
            var button = ButtonIn(page, "Longer requests");
            Assert.Equal(("Get it", true), (button.Content, button.IsEnabled));
            Answering(false, () => Click(button));
            Assert.Empty(models.Asked);
            Answering(true, () => Click(button));
            Assert.Equal(["Download 3.8 GB?", "Download 3.8 GB?"], _questions);
            Assert.Equal(["get LongerRequests"], models.Asked);
            models.Set(ModelOf.LongerRequests, GetState.Running, 1L << 30, TimeSpan.FromMinutes(4.2));
            Wait(() => Row(page, "Longer requests").Help == "1.0 of 3.8 GB, about 4 minutes left");
            Click(button);
            Wait(() => Row(page, "Longer requests").Help == "Paused. 1.0 of 3.8 GB" && Equals(button.Content, "Go on"));
            Click(button); // it had its yes
            Wait(() => Equals(button.Content, "Pause"));
            models.Set(ModelOf.LongerRequests, GetState.Metered);
            Wait(() => Equals(button.Content, "Get it anyway"));
            Click(button);
            Assert.Equal("get LongerRequests anyway", models.Asked[^1]);
            models.Set(ModelOf.LongerRequests, GetState.WrongFile);
            Wait(() => Row(page, "Longer requests").Help == "A file didn’t arrive properly" && Equals(button.Content, "Try again"));
            models.Arrive(ModelOf.LongerRequests);
            Wait(() => Equals(button.Content, "Remove"));
            Answering(true, () => Click(button));
            Assert.Equal(("remove LongerRequests", "Remove longer requests?"), (models.Asked[^1], _questions[^1]));
            Wait(() => Equals(button.Content, "Get it"));
            // Without the first one nothing works: it has a button only while it is missing.
            Assert.DoesNotContain(Look.All<Button>(Row(page, "Talking and typing")), b => b.IsVisible);
            models.Set(ModelOf.Talking, m => m with { IsHere = false });
            Wait(() => Look.All<Button>(Row(page, "Talking and typing")).Any(b => b.IsVisible && Equals(b.Content, "Get it")));
            // Why one can't go is said in its own row, until the next button.
            models.Arrive(ModelOf.FaceAndHands);
            models.WhyNotMoved = "Some of it is in use. Restart the PC and try again.";
            Wait(() => Equals(ButtonIn(page, "Face and hands").Content, "Remove"));
            Answering(true, () => Click(ButtonIn(page, "Face and hands")));
            Wait(() => Row(page, "Face and hands").Help == models.WhyNotMoved);
            Assert.DoesNotContain("in use", Row(page, "Longer requests").Help);
            models.WhyNotMoved = null;
            Answering(true, () => Click(ButtonIn(page, "Face and hands")));
            Wait(() => Equals(ButtonIn(page, "Face and hands").Content, "Get it") && !Row(page, "Face and hands").Help.Contains("in use", StringComparison.Ordinal));
            // A small one needs no question.
            Click(ButtonIn(page, "Face and hands"));
            Assert.Equal("get FaceAndHands", models.Asked[^1]);
        }, new FakeVoice(VoiceState.Ready) { Models = models });
    }

    /// <summary>"Ask before big downloads": over 100 MB, or any while the internet has a limit. Off: never.</summary>
    [Theory]
    [InlineData(true, false, true, "get LongerRequests")]
    [InlineData(true, true, true, "get LongerRequests anyway|get FaceAndHands anyway")]
    [InlineData(false, true, false, "get LongerRequests anyway|get FaceAndHands anyway")]
    public void A_large_download_is_asked_about_and_so_is_any_with_a_limit(bool asks, bool metered, bool large, string asked)
    {
        var models = new FakeModels { IsMetered = metered };
        var questions = new List<string>();
        Page((page, _) =>
        {
            foreach (var row in (string[])["Longer requests", "Face and hands"])
            {
                var before = models.Asked.Count;
                Answering(true, () => Click(ButtonIn(page, row)));
                Assert.True(models.Asked.Count == before + 1);
            }
        }, new FakeVoice(VoiceState.Ready) { Models = models }, opened: (_, live) => live.Shown.AskBigDownloads.IsOn = asks);
        Assert.StartsWith(asked.Split('|')[0], models.Asked[0], StringComparison.Ordinal);
        Assert.Equal(metered ? "get FaceAndHands anyway" : "get FaceAndHands", models.Asked[1]);
        Assert.Equal(large, asks);
    }

    /// <summary>There is no place to download from yet: a model can come from a folder, for example on a USB stick, with the same progress and pause.</summary>
    [Fact]
    public void A_missing_model_comes_from_a_folder()
    {
        var models = new FakeModels(canDownload: false);
        models.Set(ModelOf.Talking, m => m with { IsHere = false, IsOurs = false });
        models.NotInFolder[ModelOf.Talking] = "“encoder.int8.onnx” isn’t in that folder.";
        var ask = Files.Folder;
        try
        {
            Files.Folder = _ => @"E:\kit";
            Page((page, _) =>
            {
                Click(ButtonIn(page, "Talking and typing"));
                Wait(() => Row(page, "Talking and typing").Help == "“encoder.int8.onnx” isn’t in that folder.");
                models.NotInFolder.Clear();
                Click(ButtonIn(page, "Talking and typing"));
                Wait(() => Equals(ButtonIn(page, "Talking and typing").Content, "Pause"));
                Click(ButtonIn(page, "Talking and typing"));
                Wait(() => Equals(ButtonIn(page, "Talking and typing").Content, "Go on"));
                // The stick was pulled out: another folder will do.
                models.Set(ModelOf.Talking, m => m with { Getting = new Getting(GetState.Failed, 1, 2, Says: "The folder can’t be read any more") });
                Wait(() => (Row(page, "Talking and typing").Help, ButtonIn(page, "Talking and typing").Content) is ("The folder can’t be read any more", "Get from a folder"));
                models.Arrive(ModelOf.Talking);
                Wait(() => !Look.All<Button>(Row(page, "Talking and typing")).Any(b => b.IsVisible)); // it can't be removed
            }, new FakeVoice(VoiceState.Ready) { Models = models });
        }
        finally
        {
            Files.Folder = ask;
        }
        Assert.Equal([@"get Talking from E:\kit", @"get Talking from E:\kit", "pause Talking"], models.Asked);
    }

    /// <summary>As on the PC that the app is made on, and as long as there is no place to download from.</summary>
    [Fact]
    public void What_was_added_by_hand_cannot_be_removed_and_what_is_missing_comes_later()
    {
        var models = new FakeModels(canDownload: false);
        models.Set(ModelOf.Talking, m => m with { IsOurs = false });
        models.Set(ModelOf.LongerRequests, m => m with { IsHere = true });
        Page((page, _) =>
        {
            var longer = ButtonIn(page, "Longer requests");
            Assert.Equal(("Remove", false, "Added by hand", "Longer requests. Added by hand"), (longer.Content, longer.IsEnabled, longer.ToolTip, HelpOf(longer)));
            var face = ButtonIn(page, "Face and hands");
            Assert.Equal(("Get from a folder", true), (face.Content, face.IsEnabled));
            Wait(() => Row(page, "Face and hands").Help == "Smile, point and swipe. Not on this PC. Downloading it comes later");
            Assert.Equal("Added by hand", Row(page, "Longer requests version").Help);
            // The installer brings the camera's.
            models.Set(ModelOf.FaceAndHands, m => m with { IsHere = true, IsPartOfApp = true });
            Stage.Wait();
            face = ButtonIn(page, "Face and hands");
            Assert.Equal(("Remove", false, "Comes with the app"), (face.Content, face.IsEnabled, face.ToolTip));
            Assert.Equal("Added by hand", Row(page, "Where they’re kept").Help);
            Assert.False(Look.All<Button>(Row(page, "Where they’re kept")).First().IsEnabled); // "Move"
            Assert.All(Look.All<RadioButton>(Row(page, "Longer requests version")), b => Assert.False(b.IsEnabled));
        }, new FakeVoice(VoiceState.Ready) { Models = models });
    }

    [Fact]
    public void The_version_the_place_and_the_space()
    {
        var models = new FakeModels();
        models.Arrive(ModelOf.LongerRequests);
        Page((page, _) =>
        {
            var choices = Look.All<RadioButton>(Row(page, "Longer requests version")).ToList();
            Assert.Equal(["2.1 GB", "Full, 3.8 GB"], choices.Select(c => c.Content as string ?? NameOf(c)));
            Assert.Equal([false, true], choices.Select(c => c.IsChecked == true));
            Answering(false, () => choices[0].IsChecked = true);
            Assert.DoesNotContain(models.Asked, a => a.StartsWith("switch", StringComparison.Ordinal));
            Assert.Equal([false, true], choices.Select(c => c.IsChecked == true)); // it is still the one there is
            Answering(true, () => choices[0].IsChecked = true);
            Assert.Equal("switch to LongerRequestsSmaller", models.Asked[^1]);

            Assert.Equal("C: drive, 4.4 GB used", Row(page, "Where they’re kept").Help);
            var (move, free) = (Look.All<Button>(Row(page, "Where they’re kept")).First(), Look.All<Button>(Row(page, "Where they’re kept")).Last());
            Assert.True(free.IsEnabled); // it shows how large each part is
            var pick = Files.Folder;
            try
            {
                Files.Folder = _ => null;
                Click(move);
                Files.Folder = _ => "D:\\voice";
                models.WhyNotMoved = "There is not enough room.";
                Click(move);
                Wait(() => Row(page, "Where they’re kept").Help == "There is not enough room.");
                models.WhyNotMoved = null;
                Click(move);
                Wait(() => Row(page, "Where they’re kept").Help == "D: drive, 4.4 GB used");
                Assert.Equal(2, models.Asked.Count(a => a == "move D:\\voice"));
            }
            finally
            {
                Files.Folder = pick;
            }
            // The card is tested with the page Updates (RemovePagesTests).
            var show = Windows.Show;
            var cards = new List<Window>();
            Windows.Show = cards.Add;
            Click(free);
            Windows.Show = show;
            Assert.Equal("Free up space", Assert.Single(cards).Title);
        }, new FakeVoice(VoiceState.Ready) { Models = models });
    }

    [Fact]
    public void Home_has_a_card_while_something_is_downloaded()
    {
        var models = new FakeModels();
        Page((page, _) =>
        {
            Card? Shown() => Look.All<Card>(page).SingleOrDefault(c => c.IsVisible && c.Title is "Longer requests" or "Face and hands" && c.IsVisible);
            Assert.Null(Shown());
            models.Set(ModelOf.LongerRequests, GetState.Running, 1L << 30, TimeSpan.FromMinutes(20));
            Wait(() => Shown() is not null);
            Stage.Wait();
            Assert.Contains(Look.All<TextBlock>(Shown()!), t => t.Text == "1.0 of 3.8 GB, about 20 minutes left");
            Click(Called(Shown()!, "Pause"));
            Wait(() => Look.All<Button>(Shown()!).Any(b => Equals(b.Content, "Go on")));
            Click(Called(Shown()!, "Go on"));
            Assert.Equal(["pause LongerRequests", "get LongerRequests"], models.Asked);
            models.Arrive(ModelOf.LongerRequests);
            Wait(() => Shown() is null);
        }, new FakeVoice(VoiceState.Ready) { Models = models }, other: MainView.Home);
    }

    // ---- Set-up -------------------------------------------------------------------------------------------

    private static readonly PcFeature Here = new(true, null, 660_000_000), Missing = new(false, null, 4_054_068_155), Small = new(false, null, 12_000_000);

    private static readonly PcLook Pc = new("Windows 11", "Intel Core Ultra 7", "32 GB", "200 GB", 1, 1, Here, Missing, Small);

    private void SetUp(Action<SetUpView, RealSetUp, FakeVoice, FakeModels> check, Func<PcLook>? pc = null, FakeModels? models = null) => Wpf.Run(() =>
    {
        RealSetUp.ShortestCheck = TimeSpan.Zero;
        models ??= new FakeModels();
        var voice = new FakeVoice(VoiceState.Ready) { Models = models, SetUp = new SetUpParts(new SetUpProgress(null), new OwnProfile(null, 1000), new Assistant.App.Engine.WindowsUser(), () => Task.FromResult(pc?.Invoke() ?? Pc)) };
        var file = SettingsFile.Open(Path.Combine(Folder, "settings.json"));
        using var errors = new WpfErrors();
        var model = new RealSetUp(new PretendApp(), voice, new LiveSettings(file, voice), SetUpFor.Everything);
        var window = new SetUpWindow(new SetUpView("set-up/04-checking-your-pc", model));
        InWindow(window, () =>
        {
            At(model, "05-pc-check-done");
            Stage.Wait();
            check(window.View, model, voice, models);
        });
        errors.AssertNone();
        file.Saved.Wait();
    });

    private static void At(RealSetUp model, string page) => LiveAppTests.Until(() => model.CurrentScreen.EndsWith(page, StringComparison.Ordinal));

    private static string Shown(SetUpView view)
    {
        Stage.Wait();
        return string.Join("\n", Look.All<TextBlock>(view).Where(t => t.IsVisible).Select(t => t.Text));
    }

    [Fact]
    public void Set_up_asks_downloads_and_shows_how_far_it_is() => SetUp((view, model, _, models) =>
    {
        Click(Called(view, "Choose features"));
        At(model, "06-choose-features");
        model.FaceAndHands.IsOn = true;
        Assert.Contains("Download: 3.8 GB", Shown(view));
        Answering(false, () => Click(Called(view, "Install")));
        Assert.Equal(("set-up/06-choose-features", 0), (model.CurrentScreen, models.Asked.Count));
        Answering(true, () => Click(Called(view, "Install")));
        At(model, "07-installing");
        Assert.Equal(["get LongerRequests", "get FaceAndHands"], models.Asked);
        models.Set(ModelOf.LongerRequests, GetState.Running, 2L << 30, TimeSpan.FromMinutes(10));
        LiveAppTests.Until(() => model.DownloadLeft == "2.0 of 3.8 GB, about 10 minutes left");
        var shown = Shown(view);
        Assert.Contains("Getting it ready", shown);
        Assert.Contains("Talking and typing: ready", shown);
        Assert.Contains("Face and hands: 0 of 11 MB", shown);
        Assert.InRange(Look.All<ProgressBar>(view).Single(b => b.IsVisible).Value, 52, 54);
        Click(Called(view, "Pause"));
        LiveAppTests.Until(() => models.Asked[^1].StartsWith("pause", StringComparison.Ordinal));
        models.Arrive(ModelOf.FaceAndHands);
        models.Arrive(ModelOf.LongerRequests);
        LiveAppTests.Until(() => model.InstallingHeading == "It’s all here");
        Click(Called(view, "Carry on"));
        At(model, "08-your-privacy");
    });

    [Fact]
    public void Without_internet_it_says_so_and_goes_back_by_itself() => SetUp((view, model, _, models) =>
    {
        Answering(true, () => Click(Called(view, "Use recommended")));
        At(model, "07-installing");
        models.Set(ModelOf.LongerRequests, GetState.NoInternet);
        At(model, "05-no-internet");
        Assert.Contains("Longer requests: paused", Shown(view));
        Assert.Contains("1.0 of 3.8 GB saved", Shown(view));
        Assert.DoesNotContain("offline package", Shown(view));
        models.Set(ModelOf.LongerRequests, GetState.Running);
        At(model, "07-installing");
        models.Set(ModelOf.LongerRequests, GetState.NoInternet);
        At(model, "05-no-internet");
        Click(Called(view, "Carry on without it"));
        At(model, "08-your-privacy");
        models.Set(ModelOf.LongerRequests, GetState.Running); // goes on behind it, and disturbs nobody
        Stage.Wait();
        At(model, "08-your-privacy");
    });

    [Fact]
    public void A_file_that_did_not_arrive_properly() => SetUp((view, model, _, models) =>
    {
        Answering(true, () => Click(Called(view, "Use recommended")));
        At(model, "07-installing");
        models.Set(ModelOf.LongerRequests, GetState.WrongFile);
        At(model, "06-download-problem");
        Assert.Contains("Talking and typing: ready", Shown(view));
        Assert.Contains("Longer requests: A file didn’t arrive properly", Shown(view));
        Click(Called(view, "Download it again"));
        At(model, "07-installing");
        Assert.Equal(2, models.Asked.Count(a => a == "get LongerRequests"));
        models.Set(ModelOf.LongerRequests, GetState.WrongFile);
        At(model, "06-download-problem");
        Click(Called(view, "Later"));
        At(model, "08-your-privacy");
    });

    [Theory]
    [InlineData(0, "get LongerRequestsSmaller", true)]
    [InlineData(1, "move D:\\voice", true)]
    [InlineData(2, "", false)]
    public void Not_enough_space_has_three_ways_on(int way, string asked, bool longer)
    {
        var full = Pc with { LongerRequests = new(false, "Needs 6 GB of free space. This PC has 3 GB", 4_054_068_155, OnlySpace: true) };
        var pc = full;
        var pick = Files.Folder;
        Files.Folder = _ => "D:\\voice";
        try
        {
            SetUp((view, model, _, models) =>
            {
                Click(Called(view, "Use recommended"));
                At(model, "04-not-enough-space");
                Assert.Contains("Needs 6 GB of free space. This PC has 3 GB. Choose what to do.", Shown(view));
                Click(Called(view, "I’ve made space, check again"));
                LiveAppTests.Until(() => model.WhyNot.StartsWith("There is still not enough", StringComparison.Ordinal));
                model.Space.Options[way].IsSelected = true;
                Click(Called(view, "Carry on"));
                At(model, "07-installing");
                if (asked.Length > 0) Assert.Contains(asked, models.Asked);
                else Assert.Empty(models.Asked);
                Assert.Equal(longer, model.LongerRequests.IsOn);
                if (way == 1) Assert.Contains("get LongerRequests", models.Asked);
            }, () => pc);
            // And the user makes some.
            SetUp((view, model, _, models) =>
            {
                Click(Called(view, "Use recommended"));
                At(model, "04-not-enough-space");
                Stage.Wait();
                pc = Pc;
                Answering(true, () =>
                {
                    Click(Called(view, "I’ve made space, check again"));
                    At(model, "07-installing");
                });
                Assert.Contains("get LongerRequests", models.Asked);
            }, () => pc);
        }
        finally
        {
            Files.Folder = pick;
        }
    }

    [Theory]
    [InlineData(0, true, "switch to LongerRequestsSmaller")]
    [InlineData(1, true, null)]
    [InlineData(2, false, null)]
    public void Too_slow_on_this_pc(int way, bool isOn, string? asked) => SetUp((view, model, voice, models) =>
    {
        models.Arrive(ModelOf.LongerRequests);
        model.LongerRequests.IsOn = true;
        voice.Seconds = 11.6;
        model.Show("set-up/17-everything-works");
        Click(Called(view, "Practise"));
        At(model, "07-too-slow-on-this-pc");
        Assert.Contains("The test took 12 seconds. It should take under 5.", Shown(view));
        model.Slow.Options[way].IsSelected = true;
        Click(Called(view, "Carry on"));
        At(model, "18-practise-a-command-waiting");
        Assert.Equal((isOn, asked), (model.LongerRequests.IsOn, models.Asked.LastOrDefault()));
        // Only once: the user has chosen.
        Click(Called(view, "Back"));
        At(model, "17-everything-works");
        Click(Called(view, "Practise"));
        At(model, "18-practise-a-command-waiting");
    }, () => Pc with { LongerRequests = Here });

    /// <summary>The real store behind the pages, and a real download from a small server on this PC. The models are made up.</summary>
    [Fact]
    public async Task The_real_store_tells_the_pages()
    {
        using var server = new SmallServer { BytesPerSecond = 3_000_000 };
        FeatureVersion Made(string id, Part part, string file, int bytes)
        {
            var content = new byte[bytes];
            server.Files[$"/{id}/{file}"] = content;
            return new(id, part, id, id, new(), [new(file, bytes, Convert.ToHexStringLower(SHA256.HashData(content)))]);
        }
        FeatureVersion[] all = [Made("talking", Part.Talking, "t.bin", 10), Made("full", Part.LongerRequests, "OpenVINO/Qwen3-4B-int8-ov/graph.pbtxt", 1_500_000), Made("small", Part.LongerRequests, "OpenVINO/Qwen3-4B-int4-ov/graph.pbtxt", 1000), Made("camera", Part.FaceAndHands, "vision/face_detector.tflite", 10)];
        await using var store = new ModelStore(Path.Combine(Folder, "models"), Folder, null, v => new Uri(server.Address, v.Id + "/"), new DownloadHelp { IsMetered = () => false, Free = _ => long.MaxValue / 2 }, Folder, Folder, all);
        var stops = 0;
        var models = new RealModels(store, () => Task.FromResult(Interlocked.Increment(ref stops)));
        Assert.True(models.CanDownload);
        models.Get(ModelOf.LongerRequests);
        await Until(() => models.Of(ModelOf.LongerRequests).Getting is { State: GetState.Running, Percent: > 0 });
        models.Pause(ModelOf.LongerRequests);
        await Until(() => models.Of(ModelOf.LongerRequests).Getting is { State: GetState.Paused });
        server.BytesPerSecond = null;
        models.Get(ModelOf.LongerRequests);
        await Until(() => models.Of(ModelOf.LongerRequests) == new ModelNow(true, true, 1_500_000, null));
        // The other version takes its place, and the engine lets go first.
        models.SwitchTo(ModelOf.LongerRequestsSmaller);
        await Until(() => models.Of(ModelOf.LongerRequestsSmaller).IsHere && !models.Of(ModelOf.LongerRequests).IsOurs);
        Assert.Equal(1, stops);

        static async Task Until(Func<bool> done)
        {
            for (var until = Environment.TickCount64 + 10_000; !done(); await Task.Delay(5)) Assert.True(Environment.TickCount64 < until);
        }
    }
}
