using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.App.Cards;
using Assistant.App.Engine;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.Tray;
using Assistant.App.ViewModels;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Stage 7b, step 4: what the page Updates, the cards, the icon's menu and a restart do. What finds and installs versions is in UpdateTests.</summary>
public sealed class UpdatePagesTests() : PageTest("settings/10-updates")
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static bool Says(DependencyObject page, string words) => Look.All<TextBlock>(page).Any(t => t.IsVisible && t.Text == words);

    /// <summary>As it is now: there is no address, so nothing about versions works, and nothing looks as if it was on.</summary>
    [Fact]
    public void Without_a_place_for_versions_the_rows_come_later() => Page((page, _) =>
    {
        foreach (var row in (string[])["Update automatically", "Try new versions early", "Ask before big downloads"])
            Assert.Equal(("Coming later", false, false), (Row(page, row).Help, Box(page, row).IsEnabled, Box(page, row).IsChecked));
        Assert.Equal(("Coming later", false), (Row(page, "Check for updates").Help, Look.All<ComboBox>(Row(page, "Check for updates")).Single().IsEnabled));
        Assert.DoesNotContain(Look.All<Button>(page), b => b.IsVisible && Equals(b.Content, "Check now"));
    });

    [Fact]
    public void The_switches_are_saved_and_count_at_once()
    {
        var updates = new FakeUpdates();
        Page((page, _) =>
        {
            Assert.Equal(new UpdateWishes(), updates.Wishes);
            foreach (var row in (string[])["Update automatically", "Try new versions early", "Ask before big downloads"]) Toggle(Box(page, row));
            Look.All<ComboBox>(Row(page, "Check for updates")).Single().SelectedIndex = 1;
            Stage.Wait();
            Assert.Equal(new UpdateWishes(ByThemselves: false, EveryHours: 24, Early: true, MayAsk: true, AsksWhenMetered: false), updates.Wishes);
        }, new FakeVoice(VoiceState.Ready) { Updates = updates });
        Page((page, _) => Assert.Equal((false, true, "Once a day"), (Box(page, "Update automatically").IsChecked, Box(page, "Try new versions early").IsChecked, $"{Look.All<ComboBox>(Row(page, "Check for updates")).Single().SelectedItem}")),
            new FakeVoice(VoiceState.Ready) { Updates = new FakeUpdates() });
    }

    [Fact]
    public void The_card_at_the_top_says_how_it_is_and_its_button_fits()
    {
        var updates = new FakeUpdates();
        Page((page, _) =>
        {
            Assert.True(Says(page, $"Version {AppInfo.Version}") && Says(page, "It has not looked for a new one yet"));
            updates.Finds = new UpdateNow(UpdateState.UpToDate, Looked: DateTimeOffset.Now);
            Click(Called(page, "Check now"));
            Wait(() => Says(page, "You’re up to date"));
            updates.Now = new UpdateNow(UpdateState.Looking);
            Wait(() => Says(page, "Looking for a new version…") && !Called(page, "Check now").IsEnabled);
            updates.Now = new UpdateNow(UpdateState.There, "1.3.0");
            Wait(() => Says(page, "Version 1.3.0 is there"));
            updates.Now = new UpdateNow(UpdateState.Getting, "1.3.0", 64);
            Wait(() => Says(page, "64% done. You can go on using it"));
            updates.Now = new UpdateNow(UpdateState.There, "1.3.0");
            Wait(() => Look.All<Button>(page).Any(b => Equals(b.Content, "Get it")));
            Click(Called(page, "Get it"));
            Wait(() => Says(page, "Version 1.3.0 is ready") && Says(page, "It installs next time you start"));
            var restarts = 0;
            updates.RestartAsked += () => restarts++;
            Click(Called(page, "Restart now"));
            Assert.Equal((1, "check|get"), (restarts, string.Join('|', updates.Asked)));
        }, new FakeVoice(VoiceState.Ready) { Updates = updates });
    }

    /// <summary>Card 06 is only for who has asked.</summary>
    [Fact]
    public void Check_now_without_an_answer_opens_a_card_that_tries_again()
    {
        var updates = new FakeUpdates { Finds = new UpdateNow(UpdateState.NoAnswer) };
        var cards = new List<CardWindow>();
        var show = Windows.Show;
        Windows.Show = window => cards.Add((CardWindow)window);
        try
        {
            Page((page, _) =>
            {
                Click(Called(page, "Check now"));
                Wait(() => cards.Count == 1);
                Assert.True(cards[0].ShowActivated); // the user has just pressed a button for it
                Wait(() => Says(page, "Couldn’t check for updates"));
                updates.Finds = new UpdateNow(UpdateState.UpToDate);
                cards[0].Card.Main!.Command!.Execute(null);
                Wait(() => Says(page, "You’re up to date"));
                Assert.Equal((1, "check|check"), (cards.Count, string.Join('|', updates.Asked)));
            }, new FakeVoice(VoiceState.Ready) { Updates = updates });
        }
        finally
        {
            Windows.Show = show;
            Wpf.Run(() => cards.ForEach(c => c.Close()));
        }
    }

    [Fact]
    public void Privacy_turns_all_asking_off_and_updates_says_so()
    {
        var updates = new FakeUpdates();
        MainView? view = null;
        Page((page, _) =>
        {
            Toggle(Box(page, "Update checks"));
            Assert.False(updates.Wishes!.MayAsk);
            view!.Shell.Open("settings/10-updates");
            view.UpdateLayout();
            Wait(() => Says(view, "Update checks are off") && Says(view, "You can turn them on in Privacy"));
            Assert.False(Called(view, "Check now").IsEnabled);
        }, new FakeVoice(VoiceState.Ready) { Updates = updates }, other: "settings/09-privacy", opened: (main, _) => view = main);
        Page((page, _) => Assert.Equal(("Coming later", false), (Row(page, "Update checks").Help, Box(page, "Update checks").IsEnabled)), other: "settings/09-privacy"); // nothing to ask yet
    }

    /// <summary>Screens 08 and 09 of the design: the bar says it, and here are the buttons.</summary>
    [Fact]
    public void What_the_bar_has_said_has_its_button_here()
    {
        var updates = new FakeUpdates { Message = new DeveloperMessage("1", "Dictation in Word has a problem", "A fix is on its way. Notepad works") };
        var models = new FakeModels(canDownload: false);
        LiveSettings? settings = null;
        Page((page, _) =>
        {
            Assert.Equal("A fix is on its way. Notepad works", Row(page, "Dictation in Word has a problem").Help);
            Click(Look.All<Button>(Row(page, "Dictation in Word has a problem")).Single());
            Wait(() => !Look.All<SettingsRow>(page).Any(r => r.IsVisible && r.Title.StartsWith("Dictation in Word", StringComparison.Ordinal)));
            Assert.False(IsThere(page));
            settings!.Shown.FaceAndHands.IsOn = true;
            Wait(() => IsThere(page));
        }, new FakeVoice(VoiceState.Ready) { Updates = updates, Models = models }, opened: (_, live) => settings = live);

        static bool IsThere(DependencyObject page) => Look.All<SettingsRow>(page).Any(r => r.IsVisible && r.Title == "Face and hands isn’t installed");
    }

    [Theory]
    [InlineData(null, "Not checked yet")]
    [InlineData(0.0, "Checked today at 12:00 pm")]
    [InlineData(-3.0, "Checked today at 9:00 am")]
    [InlineData(-13.0, "Checked yesterday at 11:00 pm")]
    [InlineData(-49.0, "Checked on 22 December")]
    public void When_it_was_looked_is_in_words(double? hours, string words) => Assert.Equal(words, UpdateWords.Looked(hours is { } h ? Noon.AddHours(h) : null, Noon));

    // ---- The whole app ----------------------------------------------------------------------------------

    private sealed class Tray : IDisposable
    {
        private readonly Func<int, TrayIcon.IconData, bool> _ask = TrayIcon.Ask;

        public Tray() => TrayIcon.Ask = (_, _) => true;

        public void Dispose() => TrayIcon.Ask = _ask;
    }

    private void App(FakeUpdates updates, Action<LiveApp, FakeVoice, List<CardWindow>, List<bool>> check, bool acts = true, IModels? models = null)
    {
        using var tray = new Tray();
        var show = Windows.Show;
        var cards = new List<CardWindow>();
        Wpf.Run(() =>
        {
            var voice = new FakeVoice(VoiceState.Ready) { Updates = updates, Acts = acts, Models = models ?? FakeModels.AllByHand() };
            Windows.Show = window => cards.Add((CardWindow)window);
            var ended = new List<bool>();
            var file = SettingsFile.Open(Path.Combine(Folder, "settings.json"));
            var app = new LiveApp(voice, new LiveSettings(file, voice), null, ended.Add) { UpAfter = TimeSpan.FromMilliseconds(30), ReadingTime = TimeSpan.FromMilliseconds(30), LongestStop = TimeSpan.FromMilliseconds(300) };
            try
            {
                app.StartInBackground();
                check(app, voice, cards, ended);
            }
            finally
            {
                app.Quit();
                app.Window.Close();
                Windows.Show = show;
                file.Saved.Wait(); // before the folder goes
            }
        });
    }

    [Fact]
    public void It_looks_at_the_start_and_a_good_start_is_remembered() => App(new FakeUpdates(), (_, voice, cards, _) =>
    {
        var asked = ((FakeUpdates)voice.Updates).Asked;
        LiveAppTests.Until(() => asked.Contains("started"));
        Assert.Equal("tick", asked[0]);
        Assert.Empty(cards);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_an_update_a_card_comes_and_takes_no_focus(bool wentBack)
    {
        var updates = wentBack ? new FakeUpdates { WentBackFrom = "9.9.9" } : new FakeUpdates { WhatsNew = [new News("Better at names", "It was trained")] };
        App(updates, (app, _, cards, _) =>
        {
            LiveAppTests.Until(() => cards.Count == 1);
            Assert.Equal((false, true, false), (cards[0].ShowActivated, cards[0].Topmost, cards[0].ShowInTaskbar));
            var card = cards[0].Card;
            if (wentBack) Assert.Equal(($"Back on version {AppInfo.Version}", "Save a report"), (card.Title, card.Second!.Words)); // nothing is sent
            else Assert.Equal(($"You’re on version {AppInfo.Version}", "Free up space|Better at names"), (card.Title, string.Join('|', card.Rows.Select(r => r.Title))));
            card.Main!.Command!.Execute(null);
            Assert.Contains("seen", updates.Asked);
        });
    }

    [Fact]
    public void A_version_that_is_ready_is_said_once_on_the_bar_and_is_in_the_icons_menu()
    {
        var updates = new FakeUpdates();
        IReadOnlyList<TrayItem> menu = [];
        App(updates, (app, voice, cards, _) =>
        {
            updates.Now = new UpdateNow(UpdateState.Ready, "1.3.0");
            LiveAppTests.Until(() => voice.Told.Count == 1);
            updates.Now = updates.Now with { Looked = Noon };
            updates.Message = new DeveloperMessage("1", "Dictation in Word has a problem", "A fix is on its way");
            updates.Now = updates.Now with { Looked = Noon.AddDays(1) };
            LiveAppTests.Until(() => voice.Told.Count == 2);
            Assert.Equal(["UpdateReady 1.3.0 It installs next time you start", "Message Dictation in Word has a problem A fix is on its way"], voice.Told);
            menu = app.MenuNow;
            Assert.Equal("&Open|&Pause|Show the &bar|&Restart to version 1.3.0|O&K: Dictation in Word has a problem|&Quit", string.Join('|', menu.Select(m => m.Words)));
            menu[4].Do();
            Assert.Null(updates.Message);
            // The same with the buttons on the bar.
            updates.Message = new DeveloperMessage("2", "Another one", "");
            voice.PressOnBar(Assistant.Bar.BarAct.Ok);
            LiveAppTests.Until(() => updates.Message is null);
            Assert.Empty(cards); // it never restarts by itself, and only asks after three days
            Assert.DoesNotContain("install", updates.Asked);
        });
    }

    [Fact]
    public void After_three_days_it_asks_and_never_restarts_by_itself()
    {
        var updates = new FakeUpdates { Now = new UpdateNow(UpdateState.Ready, "1.3.0"), HasWaited = true };
        App(updates, (app, voice, cards, ended) =>
        {
            LiveAppTests.Until(() => cards.Count == 1);
            Assert.False(cards[0].ShowActivated);
            Assert.Equal("Version 1.3.0 is ready", cards[0].Card.Title);
            cards[0].Card.Second!.Command!.Execute(null); // "Later"
            Stage.Wait();
            Assert.Empty(ended);
        });
    }

    /// <summary>The order that matters: first nothing is going on any more, then the engine has stopped, and only then the installer begins.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the installer can't be started, as when a company blocks it
    public void Restart_now_waits_stops_everything_and_then_installs(bool installs)
    {
        var updates = new FakeUpdates { Now = new UpdateNow(UpdateState.Ready, "1.3.0"), Installs = installs };
        App(updates, (_, voice, _, ended) =>
        {
            LiveAppTests.Until(() => voice.Asked.Contains("start"));
            voice.IsBusy = true; // something is being typed
            voice.PressOnBar(Assistant.Bar.BarAct.Restart);
            voice.PressOnBar(Assistant.Bar.BarAct.Restart); // pressed twice
            for (var i = 0; i < 30; i++) Stage.Wait();
            Assert.DoesNotContain("stop", voice.Asked);
            voice.IsBusy = false;
            LiveAppTests.Until(() => ended.Count == 1);
            Assert.Contains("Updating 1.3.0", voice.Told);
            Assert.Contains("stop", voice.Asked);
            Assert.Equal(installs ? "install" : "install|start again", string.Join('|', updates.Asked.Where(a => a is "install" or "start again")));
        });
    }

    [Fact]
    public void Face_and_hands_that_is_missing_is_in_the_menu()
    {
        File.WriteAllText(Path.Combine(Folder, "settings.json"), """{ "version": 2, "faceAndHands": true }""");
        App(new FakeUpdates(), (app, voice, _, _) =>
        {
            Assert.Contains("&Add face and hands", app.MenuNow.Select(m => m.Words));
            ((FakeModels)voice.Models).Set(ModelOf.LongerRequests, GetState.Running);
            LiveAppTests.Until(() => voice.Told.Any(t => t.StartsWith("Downloading longer requests", StringComparison.Ordinal)));
            // "Add" on the bar opens the page where it can be added.
            voice.PressOnBar(Assistant.Bar.BarAct.Add);
            LiveAppTests.Until(() => app.Window.View.Shell.Current.Screen == "settings/03-features");
        }, models: new FakeModels());
    }

    [Fact]
    public void Esc_closes_a_card()
    {
        Wpf.Run(() =>
        {
            var window = new CardWindow(UpdateCards.PretendNoAnswer(), wasAsked: true);
            var closed = false;
            window.Closed += (_, _) => closed = true;
            InWindow(window, () =>
            {
                Assert.Equal("Close", Focused);
                Press(Key.Escape);
                LiveAppTests.Until(() => closed);
            });
        });
    }
}
