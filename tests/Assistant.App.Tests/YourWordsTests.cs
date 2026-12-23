using System.Windows;
using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;
using Assistant.Voice;
using static Assistant.App.Tests.Hands;
using static Assistant.App.Tests.VoiceTests;

namespace Assistant.App.Tests;

/// <summary>Stage 4: the user's own words, in the files that the engine uses at the same time.</summary>
public sealed class YourWordsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task What_is_learned_by_voice_is_in_the_list()
    {
        var files = new UserFiles(_folder);
        files.Words.Add("Karthik", ["car tick", "cartick"]);
        var lists = new RealYourWords(files, _ => { });
        await Until(() => lists.Now.Words.Count == 1);
        Assert.Equal(new Word("Karthik", "car tick, cartick"), lists.Now.Words[0]);

        files.Words.Add("Raunak", ["rownak"], learned: true);
        await Until(() => lists.Now.Words.Count == 2);
        Assert.Equal(new Word("Raunak", "rownak", IsLearned: true), lists.Now.Words[0]); // the last one first

        Assert.Null(await lists.AddAsync(new Word("Bengaluru", " beng a loo roo ,bangalore")));
        Assert.Null(await lists.ChangeAsync("raunak", new Word("Raunaq", "rownak")));
        lists.Remove(new Word("Karthik"));
        await lists.SavedAsync();
        Assert.Equal(["Raunaq|rownak|True", "Bengaluru|beng a loo roo, bangalore|False"],
            new UserFiles(_folder).Words.Terms.Select(t => $"{t.Term}|{string.Join(", ", t.SoundsLike)}|{t.Learned}"));
    }

    /// <summary>Quitting waits for what was changed last.</summary>
    [Fact]
    public async Task What_was_changed_just_before_quitting_is_in_the_file()
    {
        var voice = new RealVoice((_, print) => Made(print, _ => Task.CompletedTask), new VoiceSettings(), files: new UserFiles(_folder));
        _ = voice.YourWords.AddAsync(new Word("Raunak"));
        await voice.StopAsync();
        Assert.Equal("Raunak", Assert.Single(new UserFiles(_folder).Words.Terms).Term);
    }

    // ---- The page ---------------------------------------------------------------------------------

    [Fact]
    public void A_word_is_added_changed_and_removed() => Page((page, files) =>
    {
        var boxes = Look.All<TextBox>(page).ToList();
        (boxes[0].Text, boxes[1].Text) = ("Raunak", "rownak, ronak");
        Click(Called(page, "Add"));
        Wait(() => Rows(page).Count == 1);
        Assert.Equal(("Raunak", "Sounds like “rownak”, “ronak”", "", ""), (Rows(page)[0].Title, Rows(page)[0].Help, boxes[0].Text, boxes[1].Text));
        files.Words.Add("Bengaluru", ["bangalaru"], learned: true); // by voice
        Wait(() => Rows(page).Count == 2);
        Assert.Equal(("Bengaluru", "Sounds like “bangalaru”. Learned from your corrections"), (Rows(page)[0].Title, Rows(page)[0].Help));

        OnTop(window =>
        {
            Assert.Equal(new Size(560, 420), new Size(window.Width, window.Height));
            Assert.DoesNotContain(Look.All<TextBlock>(window), t => t is { Text: "What it is" or "Say it to test", IsVisible: true });
            var fields = Look.All<TextBox>(window).ToList();
            Assert.Equal(["Raunak", "rownak, ronak"], fields.Select(f => f.Text));
            fields[1].Text = "rownak, now";
            Click(Called(window, "Save"));
            Wait(() => Notes(window).Count == 1);
            Assert.Equal("“now” is an everyday word, so this would change it everywhere.", Notes(window)[0].Text);
            fields[1].Text = "rownak, rohnuck";
            Assert.Empty(Notes(window)); // it is being changed
            Click(Called(window, "Save"));
        }, () => Click(Look.All<Button>(page).Where(b => Equals(b.Content, "Edit")).ElementAt(1)));
        Wait(() => Rows(page)[1].Help == "Sounds like “rownak”, “rohnuck”");

        Click(Look.All<Button>(page).Single(b => NameOf(b) == "Remove Raunak"));
        Wait(() => Rows(page).Count == 1);
        Assert.Equal(["Bengaluru"], files.Words.Terms.Select(t => t.Term));
    });

    [Fact]
    public void A_refused_word_stays_in_the_box_with_the_reason_under_it() => Page((page, files) =>
    {
        var boxes = Look.All<TextBox>(page).ToList();
        (boxes[0].Text, boxes[1].Text) = ("Raunak", "right now");
        Click(Called(page, "Add"));
        Wait(() => Notes(page).Count == 1);
        Assert.Equal("“right now” is only everyday words, so this would change them everywhere.", Notes(page)[0].Text);
        Assert.Equal(("Raunak", "right now"), (boxes[0].Text, boxes[1].Text));
        boxes[1].Text = "";
        Assert.Empty(Notes(page));
        Click(Called(page, "Add"));
        Wait(() => Rows(page).Count == 1);
        boxes[0].Text = "raunak";
        Click(Called(page, "Add"));
        Wait(() => Notes(page).Count == 1);
        Assert.Equal("“raunak” is in your list already.", Notes(page)[0].Text);
        Assert.Single(files.Words.Terms);
    });

    [Fact]
    public void A_correction_made_once_is_suggested() => Page((page, files) =>
    {
        files.Corrections.Record([new("Raunak", "rownak"), new("Karthik", "cartick"), new("Deepika", "dipika")]);
        files.Corrections.Record([new("Karthik", "cartick")]); // twice: the engine has learned it
        Wait(() => Suggested(page).Count == 2);
        Assert.Equal(["Deepika", "Raunak"], Suggested(page).Select(r => r.Title));
        Assert.Equal("You corrected this once", Suggested(page)[0].Help);
        Click(Look.All<Button>(Suggested(page)[1]).Single(b => Equals(b.Content, "Add")));
        Wait(() => Suggested(page).Count == 1 && Rows(page).Count == 1);
        Assert.Equal("Sounds like “rownak”. Learned from your corrections", Rows(page)[0].Help);
        Click(Look.All<Button>(Suggested(page)[0]).Single(b => Equals(b.Content, "Ignore")));
        Wait(() => Suggested(page).Count == 0);
        Assert.Equal(["Karthik"], files.Corrections.All.Select(c => c.Term));
    });

    [Fact]
    public void Fixes_are_the_learned_sounds_and_can_be_undone() => Page((page, files) =>
    {
        files.Words.Add("Raunak", ["rownak", "ronak"], learned: true);
        files.Words.Add("Karthik", ["car tick"]); // the user's own: it is on the other tab
        files.Corrections.Record([new("Deepika", "dipika"), new("Priyanka", "prianka")]);
        Wait(() => Fixes(page).Count == 4);
        Assert.Equal(["rownak becomes Raunak", "ronak becomes Raunak", "prianka becomes Priyanka", "dipika becomes Deepika"], Fixes(page).Select(r => r.Title));
        Assert.Equal(["Learned from your corrections", "You corrected this once"], Fixes(page).Select(r => r.Help).Distinct());
        // It can be removed, not turned off, and the card that is not true is gone.
        Assert.DoesNotContain(Look.All<CheckBox>(page), c => c.IsVisible);
        Assert.DoesNotContain(Look.All<Card>(page), c => c is { Title: "Never changes", IsVisible: true });

        Click(Look.All<Button>(page).Where(b => Equals(b.Content, "Always do this")).ElementAt(1));
        Wait(() => Fixes(page)[0].Title == "dipika becomes Deepika" && Fixes(page).Count == 4);
        Click(Remove("prianka becomes Priyanka"));
        Click(Remove("ronak becomes Raunak"));
        Click(Remove("rownak becomes Raunak"));
        Wait(() => Fixes(page).Count == 1);
        Assert.Equal(["Karthik", "Deepika"], files.Words.Terms.Select(t => t.Term)); // Raunak was only learned
        Assert.Empty(files.Corrections.All);

        Button Remove(string title) => Look.All<Button>(page).Single(b => NameOf(b) == $"Remove {title}");
        static List<SettingsRow> Fixes(DependencyObject page) => Suggested(page);
    }, "settings/13-your-words-fixes");

    [Fact]
    public void A_phrase_says_what_it_does_and_can_go() => Page((page, files) =>
    {
        files.Phrases.Save("start new number list", "list_start_numbered");
        files.Phrases.Save("do something old", "no_such_command");
        Wait(() => Phrases().Count == 2);
        Assert.Equal(("“do something old”", "Does nothing now, because that command is gone"), (Phrases()[0].Title, Phrases()[0].Help));
        Assert.Equal(("“start new number list”", "Does the same as “start numbered list”"), (Phrases()[1].Title, Phrases()[1].Help));
        Click(Look.All<Button>(page).Single(b => NameOf(b) == "Remove “start new number list”"));
        Wait(() => Phrases().Count == 1);
        Assert.Equal([("do something old", "no_such_command")], files.Phrases.Load());

        List<SettingsRow> Phrases() => [.. Look.All<SettingsRow>(page).Where(r => r.DataContext is PhraseRow)];
    }, "settings/14-your-words-my-phrases");

    [Fact]
    public void A_list_is_shown_first_and_added_after_a_yes() => Page((page, files) =>
    {
        files.Words.Add("Karthik", []);
        var path = Path.Combine(_folder, "list.txt");
        File.WriteAllText(path, "Raunak = rownak\nKarthik\nwill\n" + string.Concat(Enumerable.Range(1, 14).Select(i => $"Name{i}\n")));
        var (open, save) = (Files.Open, Files.Save);
        try
        {
            Files.Open = (_, _) => path;
            foreach (var press in (string[])["Cancel", "Add 15 words"])
            {
                var shown = false;
                OnTop(window =>
                {
                    var rows = Look.All<SettingsRow>(window).Select(r => $"{r.Title}: {r.Help}").ToList();
                    Assert.Equal("Raunak: Sounds like “rownak”", rows[0]);
                    Assert.Contains("And 3 more: ", rows);
                    Assert.Equal(["Karthik: It is in your list already.", "will: “will” is an everyday word, so this would change it everywhere."], rows[^2..]);
                    Assert.Contains(Look.All<TextBlock>(window), t => t.Text == "Add 15 words?");
                    Click(Called(window, press));
                    shown = true;
                }, () =>
                {
                    Assert.DoesNotContain(Rows(page), r => r.Title == "Raunak");
                    Click(Called(page, "Import"));
                    Wait(() => shown);
                });
            }
            Wait(() => Rows(page).Count == 16);
            Assert.Equal("Raunak", Rows(page)[0].Title);
            Assert.Equal("15 words added", Row(page, "Bring in a list").Help);

            File.WriteAllBytes(path, [(byte)'P', (byte)'K', 1, 1]);
            Click(Called(page, "Import"));
            Wait(() => Row(page, "Bring in a list").Help.StartsWith("This is an Excel file", StringComparison.Ordinal));

            Files.Save = (_, name, _) => Path.Combine(_folder, name + ".csv");
            Click(Look.All<Button>(Row(page, "Save a copy")).Single());
            Wait(() => Row(page, "Save a copy").Help == "Saved as My words.csv");
            Assert.Equal(17, File.ReadAllLines(Path.Combine(_folder, "My words.csv")).Length);
            Files.Save = (_, _, _) => null; // the user has changed their mind
            Click(Look.All<Button>(Row(page, "Save a copy")).Single());
        }
        finally
        {
            (Files.Open, Files.Save) = (open, save);
        }
    });

    [Fact]
    public void A_broken_file_is_said_on_the_page_until_there_is_a_new_one()
    {
        File.WriteAllText(Path.Combine(_folder, "vocabulary.json"), "{ not json");
        Page((page, _) =>
        {
            Wait(() => Notes(page).Count == 1);
            Assert.Equal("Your words could not be read, so this list starts empty. When you add one, the old file is kept as vocabulary.json.bad.", Notes(page)[0].Text);
            Look.All<TextBox>(page).First().Text = "Raunak";
            Click(Called(page, "Add"));
            Wait(() => Notes(page).Count == 0);
        });
        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(_folder, "vocabulary.json.bad")));
    }

    private static readonly AppIndex Installed = AppIndex.Build(["Outlook", "Google Chrome", "Spotify"], new Dictionary<string, string> { ["Outlook"] = "o.lnk", ["Google Chrome"] = "c.lnk", ["Spotify"] = "s.lnk" });

    [Fact]
    public void An_app_gets_a_short_name() => Page((page, files) =>
    {
        files.Apps.Set(null, new("Winamp", "music"));
        Wait(() => Apps().Count == 1);
        Assert.Equal("It is no longer on this PC", Apps()[0].Help);
        Assert.Contains(Look.All<TextBlock>(page), t => t.Text == "Say “open” or “switch to” and the short name.");

        OnTop(window =>
        {
            var (search, say) = (Look.All<TextBox>(window).ElementAt(0), Look.All<TextBox>(window).ElementAt(1));
            var list = Look.All<ListBox>(window).Single();
            Wait(() => list.Items.Count == 3);
            Assert.Equal("Google Chrome|Outlook|Spotify", string.Join('|', list.Items.Cast<string>()));
            Assert.True(search.IsKeyboardFocused);
            Assert.False(Called(window, "Save").IsEnabled);
            Press(System.Windows.Input.Key.Down);
            Press(System.Windows.Input.Key.Down);
            Assert.Equal("Outlook", list.SelectedItem);
            search.Text = "spot";
            Assert.Equal((1, "Spotify"), (list.Items.Count, list.SelectedItem));
            search.Text = "nothing like it";
            Assert.Contains(Look.All<TextBlock>(window), t => t.Text == "No app has this name");
            search.Text = "out";
            say.Text = "spotify";
            Click(Called(window, "Save"));
            Wait(() => Notes(window).Count == 1);
            Assert.Equal("“spotify” opens Spotify already.", Notes(window)[0].Text);
            say.Text = "mail";
            Assert.Empty(Notes(window));
            Click(Called(window, "Save"));
            Wait(() => Apps().Count == 2);
        }, () => Click(Called(page, "Add an app")));
        Assert.Equal(("Outlook", "Say “open mail”"), (Apps()[1].Title, Apps()[1].Help));

        OnTop(window =>
        {
            Assert.Contains(Look.All<TextBlock>(window), t => t.Text == "Edit Outlook");
            Wait(() => Look.All<ListBox>(window).Single().SelectedItem is "Outlook");
            Assert.Equal("mail", Look.All<TextBox>(window).ElementAt(1).Text);
            Look.All<TextBox>(window).ElementAt(1).Text = "post";
            Click(Called(window, "Save"));
            Wait(() => Apps()[1].Help == "Say “open post”");
        }, () => Click(Look.All<Button>(Apps()[1]).Single(b => Equals(b.Content, "Edit"))));
        Click(Look.All<Button>(page).Single(b => NameOf(b) == "Remove Winamp"));
        Wait(() => Apps().Count == 1);
        Assert.Equal([new("Outlook", "post")], files.Apps.All);

        List<SettingsRow> Apps() => [.. Look.All<SettingsRow>(page).Where(r => r.DataContext is AppRow)];
    }, "settings/12-your-words-apps");

    /// <summary>The engine reads the names when it starts, so it starts again: once for several, and not for a word.</summary>
    [Fact]
    public async Task Another_short_name_is_one_quiet_new_start()
    {
        var files = new UserFiles(null);
        var engines = 0;
        var voice = new RealVoice((_, print) =>
        {
            engines++;
            return Made(print, _ => Task.CompletedTask);
        }, new VoiceSettings(), files: files) { Quiet = TimeSpan.FromMilliseconds(100), IsBusy = _ => false };
        files.Apps.Set(null, new("Outlook", "mail")); // before the start: nothing to start again
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        files.Words.Add("Raunak", []);
        await Task.Delay(300);
        Assert.Equal(1, engines);
        files.Apps.Set(null, new("Spotify", "music"));
        files.Apps.Set(null, new("Google Chrome", "browser"));
        await Until(() => engines == 2 && voice.Now is { State: VoiceState.Ready, IsRestarting: false });
        await Task.Delay(300);
        Assert.Equal(2, engines);
        Assert.Null(voice.Now.WentBack);
        await voice.StopAsync();
    }

    private static List<SettingsRow> Rows(DependencyObject page) => [.. Look.All<SettingsRow>(page).Where(r => r.DataContext is WordRow)];

    private static List<SettingsRow> Suggested(DependencyObject page) => [.. Look.All<SettingsRow>(page).Where(r => r.DataContext is CorrectionRow)];

    private static SettingsRow Row(DependencyObject page, string title) => Look.All<SettingsRow>(page).Single(r => r.Title == title);

    private static List<Note> Notes(DependencyObject page) => [.. Look.All<Note>(page).Where(n => n is { IsVisible: true, Text.Length: > 0 })];

    private static void Wait(Func<bool> done) => LiveAppTests.Until(done);

    /// <summary>What to do with the window that <paramref name="open"/> opens on top.</summary>
    private static void OnTop(Action<Window> check, Action open)
    {
        var show = Windows.ShowOnTop;
        try
        {
            Windows.ShowOnTop = window =>
            {
                using var errors = new WpfErrors();
                InWindow(window, () => check(window));
                errors.AssertNone();
            };
            open();
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
    }

    private void Page(Action<Pages.SettingsPage, UserFiles> check, string screen = "settings/06-your-words")
    {
        var files = new UserFiles(_folder);
        var lists = new RealYourWords(files, why => Assert.Fail(why), () => Installed);
        Wpf.Run(() =>
        {
            var voice = new FakeVoice(VoiceState.Ready) { YourWords = lists };
            var window = new MainWindow(new MainView(screen, new PretendApp(), voice, new LiveSettings(SettingsFile.Open(Path.Combine(_folder, "settings.json")), voice)));
            using var errors = new WpfErrors();
            InWindow(window, () => check(Look.All<Pages.SettingsPage>(window.View).Single(), files));
            errors.AssertNone();
        });
        lists.SavedAsync().Wait();
    }
}
