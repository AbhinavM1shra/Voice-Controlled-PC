using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

/// <summary>Part B: set-up that does what it says. Windows, this PC, the microphone and the camera are made up; everything else is the app's own.</summary>
public sealed class RealSetUpTests : IDisposable
{
    private const string Password = "blue-kettle-7"; // made up for these tests

    private static readonly PcFeature Here = new(true, null, 900_000_000), NotHere = new(false, null, null);

    private static readonly PcLook Good = new("Windows 11", "Intel Core Ultra 7", "32 GB", "200 GB", 2, 1, Here, Here, Here);

    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public RealSetUpTests() => RealSetUp.ShortestCheck = TimeSpan.Zero;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class Person(string? why) : IWindowsUser
    {
        public int Asked { get; private set; }

        public Task<string?> ConfirmAsync(nint window, string why1)
        {
            Asked++;
            return Task.FromResult(why);
        }
    }

    private SetUpParts Parts(PcLook? pc = null, string? windowsSays = null) => new(new SetUpProgress(_folder), new OwnProfile(_folder, 1000), new Person(windowsSays), () => Task.FromResult(pc ?? Good));

    /// <summary>One opening of the window, with a program behind it that is new each time.</summary>
    private void SetUp(Action<SetUpView, RealSetUp, FakeVoice> check, SetUpParts? parts = null, string screen = "set-up/01-welcome", SetUpFor? why = null, IYourWords? words = null, IModels? models = null, IActivity? activity = null) => Wpf.Run(() =>
    {
        var voice = words is null ? new FakeVoice(VoiceState.Ready) { SetUp = parts ?? Parts(), Models = models ?? FakeModels.AllByHand(), Activity = activity ?? new RealActivity(new Voice.UserFiles(null)) } : new FakeVoice(VoiceState.Ready) { SetUp = parts ?? Parts(), YourWords = words };
        var file = SettingsFile.Open(Path.Combine(_folder, "settings.json"));
        var live = new LiveSettings(file, voice);
        voice.Shown = live.Shown;
        using var errors = new WpfErrors();
        var model = new RealSetUp(new PretendApp(), voice, live, why ?? RealSetUp.For(screen));
        var window = new SetUpWindow(new SetUpView(model.StartAt(screen), model));
        InWindow(window, () => check(window.View, model, voice));
        Assert.Null(voice.Practises); // what is said counts again
        errors.AssertNone();
        voice.SetUp!.Progress.Written.Wait();
        (voice.SetUp.Profile as OwnProfile)!.Written.Wait();
        file.Saved.Wait();
    });

    /// <summary>Somebody who has a profile, and is asked for the password at each start.</summary>
    private async Task MakeAsync(bool stay = false)
    {
        var made = new OwnProfile(_folder, 1000);
        Assert.Null(await made.CreateAsync("Asha", "asha", Password, stay));
        await made.Written;
    }

    private static void At(RealSetUp model, string page) => LiveAppTests.Until(() => model.CurrentScreen.EndsWith(page, StringComparison.Ordinal));

    private static string Shown(SetUpView view) => string.Join("\n", Look.All<TextBlock>(view).Where(t => t.IsVisible).Select(t => t.Text));

    private static void Type(SetUpView view, string box, string words)
    {
        Stage.Wait();
        Look.All<TextBox>(view).Single(t => t.IsVisible && NameOf(t) == box).Text = words;
    }

    private static void TypePassword(SetUpView view, string words)
    {
        Stage.Wait();
        Look.All<PasswordBox>(Look.All<PasswordField>(view).Single()).Single().Password = words;
    }

    /// <summary>Enter, which is the coloured button at the bottom of every page.</summary>
    private static void Enter(SetUpView view, RealSetUp model, string to)
    {
        Stage.Wait();
        view.UpdateLayout();
        Press(Key.Enter);
        At(model, to);
    }

    /// <summary>From the welcome to Home, with only the keyboard and the voice.</summary>
    [Fact]
    public void The_whole_way() => SetUp((view, model, voice) =>
    {
        Assert.Equal("set-up/01-welcome", model.CurrentScreen);
        Enter(view, model, "03-create-your-profile"); // there is nobody who could sign in
        Assert.Contains("Anyone who can use your Windows account can still open the files.", Shown(view));
        Type(view, "Your name", "Asha");
        Type(view, "Profile ID", "asha");
        TypePassword(view, "abc");
        Press(Key.Enter);
        LiveAppTests.Until(() => model.WhyNot.Length > 0);
        Assert.Equal(("set-up/03-create-your-profile", "Choose a password with 4 letters or more."), (model.CurrentScreen, model.WhyNot));
        TypePassword(view, Password);
        Enter(view, model, "05-pc-check-done"); // 04 goes on by itself
        Assert.Contains("This PC can run everything", Shown(view));
        Assert.Contains("200 GB", Shown(view));
        Enter(view, model, "07-installing");
        Assert.Contains("Longer requests: ready", Shown(view));
        Assert.DoesNotContain("minutes left", Shown(view));
        Enter(view, model, "08-your-privacy");
        Assert.False(model.KeepActivity.IsOn);
        Assert.DoesNotContain("recordings", Shown(view));
        Assert.Contains("Learns a name after you correct it the same way twice", Shown(view));
        Enter(view, model, "09-your-words");
        Assert.Empty(model.Words);
        Type(view, "Type a name or word", "Priyanka");
        LiveAppTests.Until(() => Look.All<TextBox>(view).Single(t => t.IsVisible).IsKeyboardFocusWithin);
        Press(Key.Enter);
        LiveAppTests.Until(() => voice.YourWords.Now.Words.Any(w => w.Text == "Priyanka"));
        LiveAppTests.Until(() => model.Words.SequenceEqual(["Priyanka"]) && model.NewWord == "");
        Enter(view, model, "10-your-apps");
        Enter(view, model, "11-permissions");
        Enter(view, model, "13-test-your-microphone"); // without the page about Windows' own messages
        Assert.False(model.HearsYou);
        voice.Practises!.OnLevel(-20);
        LiveAppTests.Until(() => model.Levels![^1] > 40);
        voice.Practises.OnHeard(new Heard("hello", HeardKind.Nothing));
        LiveAppTests.Until(() => model.HearsYou);
        Stage.Wait();
        Assert.Contains("Heard “hello”", Shown(view));
        Enter(view, model, "15-talk-key"); // face and hands was not chosen, so there is no camera to test
        Assert.Contains("Waiting for Right Shift", Shown(view));
        voice.Practises.OnKey(true, false);
        LiveAppTests.Until(() => model.KeyWorks);
        Enter(view, model, "16-hands-free");
        voice.Now = voice.Now with { HandsFree = true };
        voice.Practises.OnKey(false, true);
        LiveAppTests.Until(() => model.HasTappedTwice);
        Stage.Wait();
        Assert.Contains("Two taps work", Shown(view));
        Enter(view, model, "17-everything-works");
        LiveAppTests.Until(() => voice.Asked.Contains("type This is a test."));
        Look.All<TextBox>(view).Single(t => t.IsVisible).Text = "This is a test."; // as voice control types it
        LiveAppTests.Until(() => model.Ready.Any(r => r.Result == "Typed a test sentence"));
        Stage.Wait();
        Assert.Contains("Everything works", Shown(view));
        Enter(view, model, "18-practise-a-command-waiting");
        voice.Practises.OnHeard(new Heard("open wood", HeardKind.Nothing));
        At(model, "19-practise-a-command-not-heard");
        Stage.Wait();
        Assert.Contains("Heard “open wood”. Nothing was done", Shown(view));
        voice.Practises.OnHeard(new Heard("open word", HeardKind.Opens, "word"));
        At(model, "20-practise-a-command-done");
        Stage.Wait();
        Assert.Contains("nothing was opened", Shown(view));
        Enter(view, model, "21-practise-numbers");
        Assert.DoesNotContain(Look.All<TextBlock>(view), t => t.IsVisible && t.Text == "2"); // voice control draws the numbers
        voice.Practises.OnHeard(new Heard("show numbers", HeardKind.ShowsNumbers));
        LiveAppTests.Until(() => model.PracticeSays.Contains("Now say the number", StringComparison.Ordinal));
        voice.Practises.OnHeard(new Heard("two", HeardKind.Clicks, "Italic"));
        LiveAppTests.Until(() => model.HasClicked);
        Assert.Equal("Clicked Italic", model.Clicked);
        Enter(view, model, "22-practise-click-this");
        Assert.False(model.HasClicked);
        voice.Practises.OnHeard(new Heard("open this", HeardKind.Other));
        LiveAppTests.Until(() => model.PracticeSays.Contains("say “click this”", StringComparison.Ordinal));
        Assert.DoesNotContain("dictate", voice.Asked);
        Enter(view, model, "23-practise-dictation");
        Assert.Equal("dictate", voice.Asked[^1]);
        Assert.Equal("", model.PracticeText);
        voice.Acts = false;
        voice.Practises.OnHeard(new Heard("um let's meet thursday no friday", HeardKind.Types, "Let’s meet Friday."));
        LiveAppTests.Until(() => model.PracticeText == "Let’s meet Friday.");
        Assert.Equal(["Left out “um”", "Kept Friday, not Thursday", "Added the full stop"], model.Tidied.Select(l => l.Text));
        Enter(view, model, "24-practise-saying-yes");
        Assert.Equal("commands", voice.Asked[^1]);
        voice.Practises.OnHeard(new Heard("yes", HeardKind.Yes));
        LiveAppTests.Until(() => model.AskSays.StartsWith("You said yes", StringComparison.Ordinal));
        Enter(view, model, "25-face-and-hands");
        Click(Called(view, "Not now"));
        At(model, "26-ready");
        Assert.False(voice.SetUp!.Progress.IsFinished);
        var closed = false;
        Window.GetWindow(view)!.Closed += (_, _) => closed = true;
        Stage.Wait();
        Press(Key.Enter);
        LiveAppTests.Until(() => closed);
        Assert.True(voice.SetUp.Progress.IsFinished);
        Assert.Equal(("Asha", true), (voice.SetUp.Profile.Name, voice.SetUp.Profile.IsSignedIn));
    });

    /// <summary>28 Dec 2026: taking the tick away deleted the list without a question. The page Activity asks first.</summary>
    [Fact]
    public async Task Taking_the_tick_from_the_list_asks_before_it_is_deleted()
    {
        const string Question = "Stop keeping this list?";
        var files = new Voice.UserFiles(_folder);
        var list = Path.Combine(_folder, "activity.jsonl");
        SetUp((view, _, voice) =>
        {
            var tick = Look.All<CheckBox>(view).Single(b => b.IsVisible && NameOf(b) == "Keep a list of what it did");
            var saved = voice.Shown!.KeepActivity;
            Assert.False(tick.IsChecked);
            ActivityTests.Toggle(tick); // that deletes nothing, so it doesn't ask
            Assert.True(saved.IsOn);
            files.Activity.Put(new Voice.ActivityEntry("a", DateTimeOffset.Now, "Opened Word", "open word"));
            LiveAppTests.Until(() => File.Exists(list));

            ActivityTests.Asked(Question, "Cancel", () => ActivityTests.Toggle(tick));
            Assert.Equal((true, true, true), (tick.IsChecked, saved.IsOn, File.Exists(list)));
            ActivityTests.Asked(Question, "Delete the list", () => ActivityTests.Toggle(tick));
            Assert.Equal((false, false), (tick.IsChecked, saved.IsOn));
            LiveAppTests.Until(() => !File.Exists(list));

            // The main window is still open behind set-up, and shows the same setting.
            saved.IsOn = true;
            Assert.True(tick.IsChecked);
        }, screen: "set-up/08-your-privacy", activity: new RealActivity(files));
        await files.Saved;
        files.Activity.Dispose();
    }

    /// <summary>28 Dec 2026: the card is chosen already, and one click took it away. For three days longer requests were off, and nobody noticed.</summary>
    [Fact]
    public void Taking_away_the_card_for_longer_requests_asks_first() => SetUp((view, model, voice) =>
    {
        const string Question = "Turn off longer requests?";
        model.Show("set-up/04-checking-your-pc");
        At(model, "05-pc-check-done");
        Click(Called(view, "Choose features"));
        At(model, "06-choose-features");
        Stage.Wait();
        var card = Look.All<System.Windows.Controls.Primitives.ToggleButton>(view).Single(b => b.IsVisible && NameOf(b)?.StartsWith("Longer requests", StringComparison.Ordinal) == true);
        var saved = voice.Shown!.LongerRequests;
        Assert.Equal((true, true), (card.IsChecked, saved.IsOn));
        ActivityTests.Asked(Question, "Cancel", () => ActivityTests.Toggle(card));
        Assert.Equal((true, true), (card.IsChecked, saved.IsOn));
        ActivityTests.Asked(Question, "Turn them off", () => ActivityTests.Toggle(card));
        Assert.Equal((false, false), (card.IsChecked, saved.IsOn));
        Assert.Equal("Off: only short commands will work", model.LongerRequestsHelp);
        ActivityTests.Toggle(card); // that takes nothing away, so it doesn't ask
        Assert.Equal((true, true), (card.IsChecked, saved.IsOn));
        // The main window is still open behind set-up, and has the same switch.
        saved.IsOn = false;
        Assert.False(card.IsChecked);
    }, Parts(Good));

    [Fact]
    public void Closed_in_the_middle_it_goes_on_at_the_same_page()
    {
        SetUp((view, model, voice) =>
        {
            Enter(view, model, "03-create-your-profile");
            Type(view, "Your name", "Asha");
            Type(view, "Profile ID", "asha");
            TypePassword(view, Password);
            Enter(view, model, "05-pc-check-done");
            Click(Called(view, "Choose features"));
            At(model, "06-choose-features");
            voice.Shown!.LongerRequests.IsOn = false; // the card itself asks first
            Enter(view, model, "07-installing");
            Enter(view, model, "08-your-privacy");
            model.KeepActivity.IsOn = true;
            Enter(view, model, "09-your-words");
        });
        // The program starts again.
        SetUp((view, model, _) =>
        {
            Assert.Equal("set-up/09-your-words", model.CurrentScreen);
            Assert.Equal((false, true), (model.LongerRequests.IsOn, model.KeepActivity.IsOn));
            Click(Called(view, "Back"));
            At(model, "08-your-privacy");
            Click(Called(view, "Back"));
            At(model, "07-installing"); // which looks at the PC again first, because it was a new start
        });
        // Not signed in any more: first that, and then on.
        var parts = Parts();
        parts.Profile.SignOut();
        SetUp((view, model, _) =>
        {
            Assert.Equal("set-up/02-sign-in", model.CurrentScreen);
            Stage.Wait();
            Assert.DoesNotContain(Look.All<Button>(view), b => b.IsVisible && Equals(b.Content, "Create a profile"));
            Type(view, "Profile ID", "ASHA");
            TypePassword(view, Password);
            Enter(view, model, "05-pc-check-done");
        }, parts);
    }

    [Fact]
    public async Task A_wrong_password_and_a_forgotten_one()
    {
        await MakeAsync();
        var parts = Parts();
        SetUp((view, model, voice) =>
        {
            Enter(view, model, "02-sign-in");
            TypePassword(view, "something else");
            Enter(view, model, "01-wrong-password");
            // The same page once more: the field is empty again and has the keyboard, so that it is noticed.
            Stage.Wait();
            TypePassword(view, "still wrong");
            Press(Key.Enter);
            LiveAppTests.Until(() => Look.All<PasswordField>(view).Single().Password.Length == 0);
            Stage.Wait();
            Assert.Contains("The ID and password don’t match.", Shown(view));
            Assert.Equal("", Look.All<PasswordField>(view).Single().Password); // not left there
            Type(view, "Profile ID", "somebody");
            TypePassword(view, Password);
            Press(Key.Enter);
            LiveAppTests.Until(() => model.SignInProblem == "This profile is not on this PC.");
            Click(Called(view, "Forgot password?"));
            At(model, "02-forgot-your-password");
            Enter(view, model, "03-create-your-profile");
            Assert.Equal(1, ((Person)voice.SetUp!.WindowsUser).Asked);
            Stage.Wait();
            Assert.Contains("Set a new password", Shown(view));
            Assert.DoesNotContain(Look.All<TextBox>(view), t => t.IsVisible && NameOf(t) == "Your name");
            TypePassword(view, "green-lamp-9");
            Enter(view, model, "05-pc-check-done");
            Assert.True(voice.SetUp.Profile.IsSignedIn);
        }, parts);
        var next = new OwnProfile(_folder, 1000);
        Assert.Equal(SignIn.Done, await next.SignInAsync("asha", "green-lamp-9", true));
        await next.Written;
    }

    [Fact]
    public async Task Windows_does_not_confirm_and_starting_again_asks_first()
    {
        await MakeAsync();
        SetUp((view, model, voice) =>
        {
            At(model, "02-sign-in");
            Click(Called(view, "Forgot password?"));
            At(model, "02-forgot-your-password");
            Stage.Wait();
            Press(Key.Enter);
            LiveAppTests.Until(() => model.WhyNot.StartsWith("Windows has no PIN", StringComparison.Ordinal));
            Stage.Wait();
            Assert.Contains("Windows has no PIN", Shown(view));
            model.Forgot.Options[1].IsSelected = true;
            var asked = new List<string>();
            using (new Catch(asked, [])) Press(Key.Enter); // the question is answered with "Cancel"
            Stage.Wait();
            Assert.Equal(["ask"], asked);
            Assert.Equal(("set-up-problems/02-forgot-your-password", true), (model.CurrentScreen, voice.SetUp!.Profile.Exists));
            Assert.DoesNotContain("forget", string.Join(' ', voice.Asked));
        }, Parts(windowsSays: "Windows has no PIN, face or fingerprint for you yet."), why: SetUpFor.SignIn);
    }

    /// <summary>
    /// 27 Dec 2026: nothing that the user has not chosen turns longer requests off. When the check has no result, they stay as they are; on the page with the
    /// cards one click takes the tick away, and then the card says what that means. Who changed it goes along for the log.
    /// </summary>
    [Fact]
    public void Only_a_choice_turns_longer_requests_off() => SetUp((view, model, voice) =>
    {
        model.Show("set-up/04-checking-your-pc");
        At(model, "05-pc-check-done");
        Click(Called(view, "Choose features"));
        At(model, "06-choose-features");
        Stage.Wait();
        Assert.Contains("“Tell Rahul I’m running late” in one go", Shown(view));
        voice.Shown!.LongerRequests.IsOn = false; // the card itself asks first
        Stage.Wait();
        Assert.Contains("Off: only short commands will work", Shown(view));
        Assert.Equal((false, "set-up/06-choose-features"), (voice.Used[^1].LongerRequests, voice.ChangedBy[^1]));
        model.LongerRequests.IsOn = true;
        // The check is running again, so there is no result: "Use recommended" must not take that for "it can't".
        typeof(RealSetUp).GetField("_pc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(model, null);
        typeof(RealSetUp).GetMethod("ChooseRecommended", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(model, null);
        Assert.True(model.LongerRequests.IsOn);
    }, Parts(Good));

    [Fact]
    public void What_this_PC_cannot_do_is_off_and_says_why()
    {
        var weak = Good with { LongerRequests = new(false, "Needs an Intel graphics chip", null), FaceAndHands = new(false, "Needs a camera", null), Cameras = 0 };
        SetUp((view, model, voice) =>
        {
            model.Show("set-up/04-checking-your-pc");
            At(model, "05-pc-check-done");
            Stage.Wait();
            Assert.Contains("This PC can run most of it", Shown(view));
            Click(Called(view, "Choose features"));
            At(model, "03-not-on-this-pc");
            Stage.Wait();
            Assert.Contains("Needs an Intel graphics chip", Shown(view));
            Assert.Contains("Needs a camera", Shown(view));
            Enter(view, model, "07-installing");
            Assert.False(model.LongerRequests.IsOn);
            model.Show("set-up/24-practise-saying-yes");
            Click(Called(view, "Skip"));
            At(model, "26-ready"); // nothing about face and hands without a camera
        }, Parts(weak));

        // One of the two: the page with the cards, one of them locked. And what is not on this PC says so.
        var folderModels = new FakeModels(canDownload: false);
        SetUp((view, model, _) =>
        {
            model.Show("set-up/04-checking-your-pc");
            At(model, "05-pc-check-done");
            Click(Called(view, "Choose features"));
            At(model, "06-choose-features");
            Stage.Wait();
            Assert.Contains("Needs a camera", Shown(view));
            Assert.Contains("Coming later", Shown(view));
            model.LongerRequests.IsOn = true;
            Enter(view, model, "07-installing");
            Stage.Wait();
            Assert.Contains("Longer requests: not on this PC. Downloading it comes later", Shown(view));
            // Until then a folder can have it, for example on a USB stick.
            var ask = Files.Folder;
            try
            {
                Files.Folder = _ => null;
                Click(Called(view, "Get from a folder")); // changed their mind
                Assert.Empty(folderModels.Asked);
                Files.Folder = _ => @"E:\kit";
                folderModels.NotInFolder[ModelOf.LongerRequests] = "“graph.pbtxt” is missing in that folder.";
                Click(Called(view, "Get from a folder"));
                LiveAppTests.Until(() => model.WhyNot == "“graph.pbtxt” is missing in that folder.");
                folderModels.NotInFolder.Clear();
                Click(Called(view, "Get from a folder"));
                LiveAppTests.Until(() => model.HasDownload);
                Assert.Equal(("", false), (model.WhyNot, model.CanGetFromFolder));
                Assert.All(folderModels.Asked, a => Assert.Equal(@"get LongerRequests from E:\kit", a));
                folderModels.Arrive(ModelOf.LongerRequests);
                LiveAppTests.Until(() => Shown(view).Contains("Longer requests: ready", StringComparison.Ordinal));
                Assert.DoesNotContain(Look.All<Button>(view), b => b.IsVisible && Equals(b.Content, "Get from a folder"));
                // A file that was copied and is another one.
                folderModels.Set(ModelOf.LongerRequests, m => m with { IsHere = false, Getting = new Getting(GetState.WrongFile, 1, 2, Says: "“graph.pbtxt” is not the right file") });
                At(model, "06-download-problem");
                Stage.Wait();
                Assert.Contains("Longer requests: “graph.pbtxt” is not the right file", Shown(view));
                // The same folder would only give the same file again.
                folderModels.Asked.Clear();
                Files.Folder = _ => null;
                Click(Called(view, "Choose a folder"));
                Stage.Wait();
                Assert.Equal((0, "set-up-problems/06-download-problem"), (folderModels.Asked.Count, model.CurrentScreen));
                Files.Folder = _ => @"F:\other";
                Click(Called(view, "Choose a folder"));
                LiveAppTests.Until(() => model.CurrentScreen == "set-up/07-installing");
                Assert.Equal([@"get LongerRequests from F:\other"], folderModels.Asked);
            }
            finally
            {
                Files.Folder = ask;
            }
        }, Parts(weak with { LongerRequests = NotHere }), models: folderModels);
    }

    [Fact]
    public void A_blocked_microphone_opens_its_page_and_goes_on_by_itself()
    {
        var opened = new List<string>();
        var open = Windows.OpenSettings;
        Windows.OpenSettings = opened.Add;
        try
        {
            SetUp((view, model, voice) =>
            {
                voice.Allows = voice.Allows with { Microphone = Permission.TurnedOff };
                model.Show("set-up/11-permissions");
                Enter(view, model, "08-microphone-blocked");
                Stage.Wait();
                Press(Key.Enter);
                LiveAppTests.Until(() => opened.SequenceEqual(["privacy-microphone"]));
                Assert.All(Look.All<CheckBox>(view).Where(b => b.IsVisible), b => Assert.False(b.IsEnabled)); // Windows has the switches
                voice.Allows = voice.Allows with { Microphone = Permission.Allowed };
                At(model, "13-test-your-microphone");
            });
            SetUp((view, model, voice) =>
            {
                voice.Allows = voice.Allows with { Microphone = Permission.BlockedByCompany, Camera = Permission.BlockedByCompany };
                model.Show("set-up/11-permissions");
                Enter(view, model, "10-blocked-by-your-company");
                var put = Clip.Put;
                var copied = "";
                try
                {
                    Clip.Put = text => (copied = text).Length > 0;
                    Stage.Wait();
                    Press(Key.Enter);
                    LiveAppTests.Until(() => copied.Length > 0);
                }
                finally
                {
                    Clip.Put = put;
                }
                Assert.Contains("LetAppsAccessMicrophone", copied);
                Assert.Contains("LetAppsAccessCamera", copied);
                Assert.DoesNotContain(Environment.UserName, copied);
                Click(Called(view, "Carry on"));
                At(model, "13-test-your-microphone");
            });
        }
        finally
        {
            Windows.OpenSettings = open;
        }
    }

    [Fact]
    public void The_camera_page_says_what_is_seen_and_notices_a_cover() => SetUp((view, model, voice) =>
    {
        model.FaceAndHands.IsOn = true;
        model.Show("set-up/13-test-your-microphone");
        Enter(view, model, "14-test-your-camera");
        Stage.Wait();
        Assert.Contains("The camera is starting", Shown(view));
        voice.Practises!.OnCamera(true, false, 0.4);
        LiveAppTests.Until(() => model.CameraLines.Count == 3);
        Assert.Equal([("Face found", false), ("No hand yet. Hold one up", true), ("Enough light", false)], model.CameraLines.Select(l => (l.Text, l.IsWaiting)));
        Click(Called(view, "Show the picture"));
        Assert.Contains("show the camera", voice.Asked);
        for (var i = 0; i < 11; i++) voice.Practises.OnCamera(false, false, 0.001);
        voice.Practises.OnCamera(false, false, 0.2); // it was only dark for a moment
        Stage.Wait();
        At(model, "14-test-your-camera");
        for (var i = 0; i < 12; i++) voice.Practises.OnCamera(false, false, 0.001);
        At(model, "09-camera-covered");
        Enter(view, model, "14-test-your-camera");
        Click(Called(view, "Skip"));
        At(model, "15-talk-key");
    });

    [Fact]
    public void The_tests_say_what_does_not_work_and_let_the_user_go_on() => SetUp((view, model, voice) =>
    {
        voice.Types = false;
        voice.Now = voice.Now with { State = VoiceState.CantHear, Words = "It can’t hear anything." };
        model.Show("set-up/13-test-your-microphone");
        Stage.Wait();
        Assert.Contains("It can’t hear anything.", Shown(view));
        Enter(view, model, "15-talk-key");
        Enter(view, model, "16-hands-free");
        Enter(view, model, "17-everything-works");
        LiveAppTests.Until(() => model.Ready.Any(r => r.Result == "The test sentence did not arrive"));
        Assert.Contains(model.Ready, r => r is { Title: "Microphone", IsProblem: true });
        Stage.Wait();
        Assert.Contains("Something doesn’t work yet", Shown(view));
        Click(Called(view, "Skip practice"));
        At(model, "26-ready");
    });

    /// <summary>From Home: only the practice, and one page.</summary>
    [Fact]
    public void Practice_and_single_pages_end_where_they_should()
    {
        var closed = false;
        SetUp((view, model, _) =>
        {
            Window.GetWindow(view)!.Closed += (_, _) => closed = true;
            Assert.Equal("set-up/18-practise-a-command-waiting", model.CurrentScreen);
            foreach (var next in (string[])["21-practise-numbers", "22-practise-click-this", "23-practise-dictation", "24-practise-saying-yes"])
            {
                Click(Called(view, "Skip"));
                At(model, next);
            }
            Click(Called(view, "Skip"));
            LiveAppTests.Until(() => closed);
        }, screen: "set-up/18-practise-a-command-waiting");
        closed = false;
        SetUp((view, model, voice) =>
        {
            Window.GetWindow(view)!.Closed += (_, _) => closed = true;
            Click(Called(view, "Set it up"));
            LiveAppTests.Until(() => model.CurrentScreen == "face-and-hands/01-choose-what-to-use");
            Click(Called(view, "Not now"));
            LiveAppTests.Until(() => closed);
            Assert.False(model.FaceAndHands.IsOn);
        }, screen: "set-up/25-face-and-hands");
        Assert.Null(new SetUpProgress(_folder).Page); // that was not set-up itself
    }

    [Fact]
    public void Of_the_most_used_apps_those_that_are_there_are_offered()
    {
        string[] installed = ["Excel", "Microsoft Edge", "Some Game", "Word"];
        var words = new RealYourWords(new Voice.UserFiles(null), _ => { }, () => Voice.AppIndex.Build(installed, installed.ToDictionary(a => a, a => a + ".lnk")));
        SetUp((view, model, voice) =>
        {
            model.Show("set-up/10-your-apps");
            LiveAppTests.Until(() => model.Apps.Count > 0);
            Assert.Equal([("Microsoft Edge", "browser"), ("Word", "documents"), ("Excel", "sheets")], model.Apps.Select(a => (a.App.Name, a.App.Say)));
            Assert.All(model.Apps, a => Assert.False(a.Use.IsOn));
            model.Apps[0].Use.IsOn = true;
            LiveAppTests.Until(() => words.Now.Apps.Any(a => a is { Name: "Microsoft Edge", Say: "browser" }));
            model.Apps[0].Use.IsOn = false;
            LiveAppTests.Until(() => words.Now.Apps.Count == 0);
            Assert.Equal("", model.WhyNot);
        }, words: words);
        // On a PC with none of them it looks once, and not again and again.
        var looks = 0;
        SetUp((view, model, voice) =>
        {
            model.Show("set-up/10-your-apps");
            LiveAppTests.Until(() => looks > 0);
            Stage.Wait();
            for (var i = 0; i < 20; i++)
            {
                Thread.Sleep(10);
                Stage.Wait();
            }
            Stage.Wait();
            Assert.Empty(model.Apps);
            Assert.InRange(looks, 1, 2); // once for the lists themselves, and once for the page
        }, words: new RealYourWords(new Voice.UserFiles(null), _ => { }, () =>
        {
            looks++;
            return Voice.AppIndex.Build([], new Dictionary<string, string>());
        }));
    }

    /// <summary>For screen readers and for voice: every control of every page has a name, and the keyboard begins somewhere.</summary>
    [Fact]
    public void Every_control_of_the_real_pages_has_a_name() => SetUp((view, model, voice) =>
    {
        model.FaceAndHands.IsOn = true;
        model.Show("set-up/04-checking-your-pc");
        At(model, "05-pc-check-done");
        var pages = ScreenList.All.Select(s => s.Name).Where(n => n.StartsWith("set-up", StringComparison.Ordinal)).ToList();
        Assert.Equal(36, pages.Count);
        foreach (var page in pages.Where(p => p is not ("set-up/04-checking-your-pc" or "set-up/12-windows-permission-messages")))
        {
            model.Show(page);
            Assert.Equal(page, model.CurrentScreen);
            Stage.Wait();
            view.UpdateLayout();
            foreach (var control in Look.All<Control>(view).Where(c => c is { IsVisible: true, Focusable: true, IsTabStop: true }))
                Assert.False(string.IsNullOrWhiteSpace(NameOf(control)), $"{page}: a {control.GetType().Name} has no name");
            LiveAppTests.Until(() => view.IsKeyboardFocusWithin);
            Assert.NotEqual("nothing", Focused);
        }
    });

    // ---- Found in the review of 24 December ------------------------------------------------------------

    /// <summary>Gone on after a new start, at a page after the check: then it looks behind the page, and doesn't say what it can't know.</summary>
    [Fact]
    public async Task Gone_on_later_it_still_knows_the_PC()
    {
        await MakeAsync(stay: true);
        var progress = new SetUpProgress(_folder);
        progress.At("set-up/17-everything-works");
        await progress.Written;
        var look = new TaskCompletionSource<PcLook>();
        SetUp((view, model, voice) =>
        {
            Assert.Equal("set-up/17-everything-works", model.CurrentScreen);
            model.LongerRequests.IsOn = true;
            model.FaceAndHands.IsOn = true;
            Assert.Contains(model.Ready, c => c is { Title: "Longer requests", Result: "Not known yet", IsDone: false });
            look.SetResult(Good with { LongerRequests = NotHere, Cameras = 0 });
            LiveAppTests.Until(() => model.Ready.Any(c => c is { Title: "Longer requests", Result: "Not on this PC yet" }));
            Assert.Contains(model.Ready, c => c is { Title: "Camera", Result: "Allowed" });
            model.Show("set-up/24-practise-saying-yes");
            Click(Called(view, "Skip"));
            At(model, "26-ready"); // there is no camera
        }, Parts() with { LookAtPc = () => look.Task }, models: new FakeModels(canDownload: false));
        // And "Back" to the pages about the PC looks first.
        progress = new SetUpProgress(_folder);
        progress.At("set-up/08-your-privacy");
        await progress.Written;
        SetUp((view, model, _) =>
        {
            model.Show("set-up/07-installing");
            Assert.Equal("set-up/04-checking-your-pc", model.CurrentScreen);
        }, Parts() with { LookAtPc = () => new TaskCompletionSource<PcLook>().Task });
    }

    [Fact]
    public async Task Somebody_who_is_signed_in_is_not_asked_for_a_profile()
    {
        var progress = new SetUpProgress(_folder);
        progress.At("set-up/03-create-your-profile");
        await progress.Written;
        await MakeAsync(stay: true); // on the page "Your profile" meanwhile
        SetUp((_, model, _) => At(model, "05-pc-check-done"));
        SetUp((view, model, _) =>
        {
            model.Show("set-up/01-welcome");
            Enter(view, model, "05-pc-check-done");
        });
    }

    [Fact]
    public async Task A_new_password_keeps_the_user_signed_in_when_they_want_that()
    {
        await MakeAsync(stay: false);
        SetUp((view, model, _) =>
        {
            Enter(view, model, "02-sign-in");
            Stage.Wait();
            Click(Called(view, "Forgot password?"));
            At(model, "02-forgot-your-password");
            Enter(view, model, "03-create-your-profile");
            model.StaySignedIn.IsOn = true;
            TypePassword(view, "green-lamp-9");
            Enter(view, model, "05-pc-check-done");
        });
        Assert.True(new OwnProfile(_folder, 1000).IsSignedIn);
    }

    [Fact]
    public void A_camera_that_gives_nothing_is_said_after_a_while()
    {
        var longest = RealSetUp.LongestCamera;
        RealSetUp.LongestCamera = TimeSpan.FromMilliseconds(50);
        try
        {
            SetUp((view, model, voice) =>
            {
                model.FaceAndHands.IsOn = true;
                model.Show("set-up/14-test-your-camera");
                LiveAppTests.Until(() => model.CameraSays.StartsWith("The camera gives no picture.", StringComparison.Ordinal));
                voice.Practises!.OnCamera(true, true, 0.5); // it only took longer
                LiveAppTests.Until(() => model.CameraSays.Length == 0);
            });
        }
        finally
        {
            RealSetUp.LongestCamera = longest;
        }
    }

    /// <summary>The switch "Start by itself in a text box" on the page Dictation: set-up says what is true for it, also when it changes meanwhile.</summary>
    [Fact]
    public void It_says_how_dictation_starts_as_the_user_has_chosen() => SetUp((view, model, voice) =>
    {
        Assert.Contains("Say “dictation mode”, and talk into any text box", Shown(view));
        voice.Shown!.StartInTextBoxes.IsOn = true;
        Stage.Wait();
        Assert.Contains("Put the cursor in a text box and just talk", Shown(view));
        Assert.DoesNotContain("dictation mode", Shown(view));

        model.Show("set-up/23-practise-dictation");
        At(model, "23-practise-dictation");
        Stage.Wait();
        Assert.Contains("In other apps too, put the cursor in a text box and just talk.", Shown(view));
        Assert.Equal("dictate", voice.Asked[^1]); // on this page also before the cursor is in the box
        voice.Practises!.OnHeard(new Heard("see you at five", HeardKind.Nothing));
        LiveAppTests.Until(() => model.PracticeSays.Contains("Put the cursor in the box", StringComparison.Ordinal));
        voice.Shown.StartInTextBoxes.IsOn = false;
        Stage.Wait();
        Assert.Contains("In other apps, say “dictation mode” first", Shown(view));
    });

    [Fact]
    public void Practice_leaves_out_what_is_turned_off_and_face_and_hands_that_nobody_can_get()
    {
        SetUp((view, model, voice) =>
        {
            voice.Shown!.ClickThis.IsOn = false;
            model.Show("set-up/21-practise-numbers");
            Click(Called(view, "Skip"));
            At(model, "23-practise-dictation");
        });
        File.Delete(Path.Combine(_folder, SetUpProgress.FileName)); // from the beginning
        SetUp((view, model, voice) =>
        {
            (voice.Shown!.ClickThis.IsOn, voice.Shown.Dictation.IsOn) = (false, false);
            model.Show("set-up/22-practise-click-this");
            At(model, "24-practise-saying-yes"); // both are off
            Click(Called(view, "Skip"));
            At(model, "26-ready");
        }, Parts(Good with { FaceAndHands = NotHere }), models: new FakeModels(canDownload: false));
        // It can be got: then that begins, and the camera is used when it has arrived.
        var models = new FakeModels();
        SetUp((view, model, _) =>
        {
            model.Show("set-up/25-face-and-hands");
            Click(Called(view, "Set it up"));
            LiveAppTests.Until(() => model.CurrentScreen == "face-and-hands/01-choose-what-to-use");
            Stage.Wait();
            Click(Called(view, "Next"));
            At(model, "26-ready");
            Assert.True(model.FaceAndHands.IsOn);
            Assert.Contains("get FaceAndHands", models.Asked);
        }, Parts(Good with { FaceAndHands = NotHere }), models: models);
    }

    [Fact]
    public void Too_slow_without_a_smaller_version_to_get_doesn_t_offer_one() => SetUp((view, model, voice) =>
    {
        model.LongerRequests.IsOn = true;
        voice.Seconds = 20;
        model.Show("set-up/17-everything-works");
        LiveAppTests.Until(() => model.TestTook.Contains("20", StringComparison.Ordinal));
        Click(Called(view, "Practise"));
        At(model, "07-too-slow-on-this-pc");
        Stage.Wait();
        Assert.DoesNotContain("Use the smaller version", Shown(view));
        Assert.True(model.Slow.Options[1].IsSelected);
    });

    [Fact]
    public void A_closed_set_up_goes_out_of_memory()
    {
        var voice = new FakeVoice(VoiceState.Ready) { SetUp = Parts() };
        var file = SettingsFile.Open(Path.Combine(_folder, "settings.json"));
        var live = Wpf.Run(() => new LiveSettings(file, voice));
        var gone = new WeakReference[3];
        for (var i = 0; i < gone.Length; i++) gone[i] = Wpf.Run(Opened);
        for (var i = 0; i < 20 && gone.Any(g => g.IsAlive); i++)
        {
            Wpf.Run(Stage.Wait);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        // WPF itself holds on to the last window for a while.
        Assert.InRange(gone.Count(g => g.IsAlive), 0, 1);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        WeakReference Opened()
        {
            var model = new RealSetUp(new PretendApp(), voice, live, SetUpFor.Practice);
            var window = new SetUpWindow(new SetUpView(model.StartAt("set-up/18-practise-a-command-waiting"), model));
            InWindow(window, () => { });
            return new WeakReference(model);
        }
    }
}
