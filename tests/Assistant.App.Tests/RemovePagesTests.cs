using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Assistant.App.Cards;
using Assistant.App.Engine;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.Tray;
using Assistant.Theme;
using Assistant.Voice;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>
/// Stage 7b, step 5: "Remove" and "Free up space" on the page Updates. The installer is never started here, and Windows' list and the folders are made
/// up. What is deleted, and what never is, is in the engine's RemovalTests.
/// </summary>
public sealed class RemovePagesTests() : PageTest("settings/10-updates")
{
    private sealed class FakeRemoval(bool canRemove = true) : IRemoval
    {
        public bool CanRemove => canRemove;

        public bool Works { get; set; } = true;

        public List<string> Begun { get; } = [];

        public void Ask(bool keepsUser) => Asked?.Invoke(keepsUser);

        public event Action<bool>? Asked;

        public bool Begin(bool keepsUser)
        {
            Begun.Add(keepsUser ? "keeps" : "all");
            return Works;
        }
    }

    private sealed class List : IStartList
    {
        public Dictionary<string, string> All { get; } = [];

        public string? Get(string name) => All.GetValueOrDefault(name);

        public void Set(string name, string command) => All[name] = command;

        public void Delete(string name) => All.Remove(name);

        public bool IsTurnedOffInWindows(string name) => false;
    }

    /// <summary>Cards don't open: the test gets them.</summary>
    private static List<CardWindow> Cards(Action<List<CardWindow>> work)
    {
        var cards = new List<CardWindow>();
        var show = Windows.Show;
        Windows.Show = window => cards.Add((CardWindow)window);
        try
        {
            work(cards);
        }
        finally
        {
            Windows.Show = show;
        }
        return cards;
    }

    [Fact]
    public void A_copy_that_is_not_installed_cannot_be_removed_here() => Page((page, _) =>
    {
        var remove = Called(page, "Remove");
        Assert.Equal((false, "Only when it is installed"), (remove.IsEnabled, remove.ToolTip));
        Assert.False(RealRemoval.OfThisCopy().CanRemove); // these tests run inside the repository
        RealRemoval.OnRemoved(); // and the installer's step does nothing in it
        Assert.True(Directory.Exists(Repo.Root));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Remove_opens_a_card_that_asks_whether_the_words_stay(bool keeps)
    {
        var removal = new FakeRemoval();
        var asked = new List<bool>();
        removal.Asked += asked.Add;
        Cards(cards => Page((page, _) =>
        {
            Click(Called(page, "Remove"));
            var card = Assert.Single(cards).Card;
            Assert.Equal(($"Remove {AppInfo.Name}?", "Keep my words and settings for next time", true), (card.Title, card.Tick, card.IsTicked));
            card.Second!.Command!.Execute(null); // "Cancel"
            Assert.Empty(asked);
            card.IsTicked = keeps;
            card.Main!.Command!.Execute(null);
            Assert.Equal([keeps], asked);
        }, new FakeVoice(VoiceState.Ready) { Removal = removal }));
    }

    [Fact]
    public void Free_up_space_shows_the_real_sizes_and_what_can_go()
    {
        var models = new FakeModels();
        models.Set(ModelOf.LongerRequests, m => m with { IsHere = true, IsOurs = true });
        models.Set(ModelOf.FaceAndHands, m => m with { IsHere = true, IsPartOfApp = true });
        models.CanFreeUp = 2_000_000_000;
        var show = Windows.ShowOnTop;
        Cards(cards => Page((page, voice) =>
        {
            Click(Called(page, "Look"));
            var window = Assert.Single(cards);
            InWindow(window, () =>
            {
                string Rows() => string.Join('|', window.Card.Rows.Select(r => $"{r.Title}, {r.Help}, {r.Button?.Words ?? r.Note}"));
                Assert.Equal("Longer requests, 3.8 GB, Remove|Face and hands, 11 MB, Comes with the app|Downloads that aren’t used, 1.9 GB, Delete|Talking and typing, 629 MB, Needed", Rows());
                // A screen reader tells the buttons apart by their rows.
                Assert.Equal(["Remove: Longer requests", "Delete: Downloads that aren’t used"], Look.All<Button>(window).Where(b => b.IsVisible && b.Content is "Remove" or "Delete").Where(b => b.IsVisible).Select(b => $"{NameOf(b)}: {HelpOf(b).Split('.')[0]}"));
                Windows.ShowOnTop = question => InWindow(question, () => Click(Look.All<Button>(question).Single(b => b.Name == "Yes")));
                window.Card.Rows[0].Button!.Command!.Execute(null);
                window.Card.Rows[2].Button!.Command!.Execute(null);
                Wait(() => models.Asked.Contains("free up"));
                Assert.Contains("remove LongerRequests", models.Asked);
                models.Set(ModelOf.LongerRequests, m => m with { IsHere = false });
                Wait(() => Rows() == "Face and hands, 11 MB, Comes with the app|Talking and typing, 629 MB, Needed");
            });
        }, new FakeVoice(VoiceState.Ready) { Models = models }));
        Windows.ShowOnTop = show;
    }

    // ---- What happens then ----------------------------------------------------------------------------------

    /// <summary>First the app, its engine, microphone and camera; then the installer.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the installer can't be started
    public void The_app_has_stopped_before_the_installer_begins(bool works)
    {
        var ask = TrayIcon.Ask;
        var tell = LiveApp.Tell;
        var told = new List<string>();
        (TrayIcon.Ask, LiveApp.Tell) = ((_, _) => true, told.Add);
        try
        {
            Wpf.Run(() =>
            {
                var removal = new FakeRemoval { Works = works };
                var voice = new FakeVoice(VoiceState.Ready) { Removal = removal };
                var ended = new List<bool>();
                var app = new LiveApp(voice, new LiveSettings(SettingsFile.Open(Path.Combine(Folder, "settings.json")), voice), null, ended.Add) { LongestStop = TimeSpan.FromMilliseconds(300) };
                app.StartInBackground();
                voice.IsBusy = true;
                removal.Ask(true);
                for (var i = 0; i < 20; i++) Stage.Wait();
                Assert.Empty(removal.Begun);
                voice.IsBusy = false;
                LiveAppTests.Until(() => ended.Count == 1);
                Assert.Contains("stop", voice.Asked);
                Assert.Equal(["keeps"], removal.Begun);
                Assert.Equal(works ? 0 : 1, told.Count);
                app.Window.Close();
            });
        }
        finally
        {
            (TrayIcon.Ask, LiveApp.Tell) = (ask, tell);
        }
    }

    [Fact]
    public void The_installer_is_started_with_its_own_word_and_the_wish_to_keep_is_written_down()
    {
        var local = Path.Combine(Folder, "Local");
        var data = Directory.CreateDirectory(Path.Combine(local, "TestIdData", "user")).Parent!.FullName;
        var mark = Path.Combine(data, Removal.KeepMark);
        var started = new List<string>();
        var removal = new RealRemoval(@"C:\x\Update.exe", new Removal("TestId", local), (program, options) => started.Add($"{program} {string.Join(' ', options)} {File.Exists(mark)}"));
        Assert.True(removal.CanRemove);
        Assert.True(removal.Begin(keepsUser: true));
        Assert.True(removal.Begin(keepsUser: false));
        Assert.Equal([@"C:\x\Update.exe uninstall True", @"C:\x\Update.exe uninstall False"], started);
        // It can't be started: then the next removal must not find the wish of this one.
        Assert.False(new RealRemoval(@"C:\x\Update.exe", new Removal("TestId", local), (_, _) => throw new Win32Exception(5)).Begin(keepsUser: true));
        Assert.False(File.Exists(mark));
    }

    /// <summary>The step that Velopack starts, from here and from Windows Settings: half a minute, and no window.</summary>
    [Fact]
    public void It_ends_what_runs_then_the_start_list_and_then_the_files()
    {
        var local = Path.Combine(Folder, "Local");
        var settings = Path.Combine(local, "TestIdData", "user", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, "{}");
        var list = new List();
        (list.All["TestId"], list.All["VoiceAccess"], list.All["Other"]) = ("x", "y", "z");
        var order = "";
        RealRemoval.Remove(() => order = $"{File.Exists(settings)} {list.All.Count}", new StartWithWindows(list, @"C:\x\Assistant.App.exe", "TestId"), new Removal("TestId", local));
        Assert.Equal("True 3", order);
        Assert.Equal(["Other", "VoiceAccess"], list.All.Keys.Order());
        Assert.False(Directory.Exists(Path.Combine(local, "TestIdData")));
        Assert.True(RealRemoval.ForTheApp + RealRemoval.ForDeleting < TimeSpan.FromSeconds(28));
    }

    [Theory]
    [InlineData("TestId", @"C:\Users\me\AppData\Local\TestId", true)]
    [InlineData("TestId", @"C:\Users\me\AppData\Local\TestId\", true)]
    [InlineData("TestId", @"C:\Users\me\Desktop\voice\logs\setup", false)]
    [InlineData("Another", @"C:\Users\me\AppData\Local\TestId", false)]
    public void Only_the_copy_in_its_own_place_removes_anything(string app, string root, bool may) => Assert.Equal(may, RealRemoval.IsOurPlace("TestId", app, root, @"C:\Users\me\AppData\Local"));

    [Fact]
    public void A_running_app_is_asked_to_end_under_its_own_name()
    {
        var id = "test" + Guid.NewGuid().ToString("N");
        Assert.True(QuitSignal.Ask(id, TimeSpan.FromSeconds(5))); // none runs
        var signal = QuitSignal.Listen(id);
        signal.Asked += signal.Dispose; // as when the program ends
        Assert.True(QuitSignal.Ask(id, TimeSpan.FromSeconds(5)));
        using var deaf = QuitSignal.Listen(id);
        Assert.False(QuitSignal.Ask(id, TimeSpan.FromMilliseconds(200)));
    }
}
