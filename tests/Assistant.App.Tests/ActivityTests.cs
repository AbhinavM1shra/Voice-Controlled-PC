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

namespace Assistant.App.Tests;

/// <summary>Stage 4, step 7: the page Activity, with the engine's own list behind it.</summary>
public sealed class ActivityTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    private string File_ => Path.Combine(_folder, "activity.jsonl");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("Opened Word", "open word", null, null, false, "You said “open word”, 3:28 pm")]
    [InlineData("Clicked Send", "click send", "yes", null, false, "You said “click send”, then “yes”, 3:28 pm")]
    [InlineData("Typed 2 words in Notepad", "um hello there", null, "Hello\nthere", false, "You dictated “Hello there”, 3:28 pm")]
    [InlineData("Did nothing", "open no bad", null, null, true, "It heard “open no bad” and wasn’t sure, 3:28 pm")]
    [InlineData("Did nothing", "hm", null, null, false, "It heard “hm”, 3:28 pm")]
    public void Each_line_says_what_was_heard_and_when(string did, string heard, string? answer, string? text, bool unsure, string help)
    {
        var at = new DateTimeOffset(new DateTime(2026, 12, 24, 15, 28, 0));
        var line = RealActivity.Line(new ActivityEntry("a", at, did, heard, answer, text, unsure));
        Assert.Equal((did, help, text ?? "", text is not null), (line.Did, line.Help, line.Text, line.IsDictation));
        var long_ = RealActivity.Line(new ActivityEntry("a", at, did, heard, Text: string.Join(' ', Enumerable.Repeat("word", 90))));
        Assert.Equal((449, true), (long_.Text.Length, long_.Help.Length < 180)); // Copy has all of it
    }

    [Theory]
    [InlineData("2026-12-24", "Today")]
    [InlineData("2026-12-23", "Yesterday")]
    [InlineData("2026-12-21", "Monday 21 December")]
    [InlineData("2025-12-31", "31 December 2025")]
    public void Days_have_names(string day, string title) => Assert.Equal(title, ActivityDay.TitleOf(DateTime.Parse(day, System.Globalization.CultureInfo.InvariantCulture), new DateTime(2026, 12, 24)));

    [Fact]
    public void Lines_come_while_the_page_is_open_and_are_by_day() => Page((page, list) =>
    {
        Assert.Equal(["Today"], Cards(page));
        Assert.Contains(Look.All<TextBlock>(page), t => t.Text == "Nothing here yet");
        Put(list, "a", days: 8);
        Put(list, "b", days: 1);
        Put(list, "c", text: "Hello there.");
        Wait(() => Rows(page).Count == 3);
        Assert.Equal(["Today", "Yesterday", ActivityDay.TitleOf(DateTime.Today.AddDays(-8), DateTime.Today)], Cards(page));
        Put(list, "d", did: "Opened Word");
        Put(list, "d", did: "Opened Word, typed 2 words");
        Wait(() => Rows(page)[0].Title == "Opened Word, typed 2 words");
        Assert.Equal(4, Rows(page).Count);

        // Only a dictation has a button, and it copies all of it.
        var copied = new List<string>();
        var (put, tip) = (Clip.Put, Tip.Open);
        try
        {
            Clip.Put = text =>
            {
                copied.Add(text);
                return copied.Count == 1;
            };
            Tip.Open = _ => { };
            var copy = Called(page, "Copy");
            Click(copy);
            Assert.Equal(("Copied", copy), (Tip.Current!.Content, Tip.Current.PlacementTarget));
            Click(copy);
            Assert.Equal("Another app is using the clipboard. Try again", Tip.Current.Content);
        }
        finally
        {
            (Clip.Put, Tip.Open) = (put, tip);
        }
        Assert.Equal(["Hello there.", "Hello there."], copied);

        // The search looks into the whole text, and the filter works with it.
        Look.All<TextBox>(page).First().Text = "there";
        Wait(() => Rows(page).Count == 1);
        Look.All<RadioButton>(page).Single(b => Equals(b.Content, "Commands")).IsChecked = true;
        Wait(() => Rows(page).Count == 0);
        Assert.Contains(Look.All<TextBlock>(page), t => t.Text == "Nothing found");
    });

    [Fact]
    public void A_long_list_is_drawn_in_parts_and_what_is_read_stays_where_it_is() => Page((page, list) =>
    {
        for (var i = 0; i < 150; i++) Put(list, $"{i}", heard: i == 3 ? "zebra" : "um");
        Wait(() => Rows(page).Count == 100);
        Look.All<TextBox>(page).First().Text = "zebra";
        Wait(() => Rows(page).Count == 1); // also what is not drawn is found
        Look.All<TextBox>(page).First().Text = "";
        Wait(() => Rows(page).Count == 100);

        var scroller = Look.All<ScrollViewer>(page).First(s => s.Name == "Scroller");
        scroller.ScrollToVerticalOffset(900);
        page.UpdateLayout();
        var read = Rows(page)[15];
        var before = read.TranslatePoint(default, page).Y;
        Put(list, "new", did: "Opened Word");
        Wait(() => Rows(page)[0].Title == "Opened Word");
        page.UpdateLayout();
        Assert.Equal(before, read.TranslatePoint(default, page).Y, 1.0);

        var offset = scroller.VerticalOffset;
        Click(Called(page, "Show more"));
        Wait(() => Rows(page).Count == 151); // all of them
        page.UpdateLayout();
        Assert.Equal(offset, scroller.VerticalOffset, 1.0);
        Assert.DoesNotContain(Look.All<Button>(page), b => Equals(b.Content, "Show more"));

        // At the top the new line is seen.
        scroller.ScrollToTop();
        page.UpdateLayout();
        Put(list, "newer");
        Wait(() => Rows(page).Count == 152);
        page.UpdateLayout();
        Assert.Equal(0, scroller.VerticalOffset);
    });

    [Fact]
    public async Task It_is_only_kept_when_the_user_wants_that_and_deleted_after_a_yes()
    {
        SettingsFile? settings = null;
        Page((page, list) =>
        {
            Put(list, "a");
            var keep = Look.All<CheckBox>(page).Single();
            var days = Look.All<ComboBox>(page).Single();
            Assert.Equal((false, false, "When the list is kept"), (keep.IsChecked, days.IsEnabled, Row(page, "Delete after").Help));
            Assert.Equal("Only on this PC. When this is off, the list is gone when you quit", Row(page, "Keep this list").Help);
            Toggle(keep);
            Assert.Equal((true, true, "Older items go by themselves", "30 days"), (keep.IsChecked, days.IsEnabled, Row(page, "Delete after").Help, days.SelectedItem.ToString()));
            days.SelectedIndex = 0;
            Wait(() => File.Exists(File_));

            // "No" leaves everything as it is.
            Asked("Stop keeping this list?", "Cancel", () => Toggle(keep));
            Assert.True(keep.IsChecked);
            Assert.True(File.Exists(File_));
            Asked("Delete all of it?", "Cancel", () => Click(Called(page, "Delete")));
            Assert.Single(list.All);
            Asked("Delete all of it?", "Delete", () => Click(Called(page, "Delete")));
            Wait(() => Rows(page).Count == 0 && !File.Exists(File_));
            Put(list, "b");
            Wait(() => File.Exists(File_));
        }, opened: f => settings = f);
        await settings!.Saved;
        Assert.Equal((true, 7), (SettingsFile.Open(Path.Combine(_folder, "settings.json")).Start.KeepsActivity, settings.Start.ActivityDays == 30 ? 7 : 0));
        Assert.Equal(7, SettingsFile.Open(Path.Combine(_folder, "settings.json")).Start.ActivityDays);

        // The next time it is there, until it is turned off.
        Page((page, _) =>
        {
            Wait(() => Rows(page).Count == 1);
            var keep = Look.All<CheckBox>(page).Single();
            Assert.True(keep.IsChecked);
            Asked("Stop keeping this list?", "Delete the list", () => Toggle(keep));
            Assert.False(keep.IsChecked);
            Wait(() => !File.Exists(File_) && Rows(page).Count == 0);
        });
    }

    [Fact]
    public void It_can_be_saved_as_a_table() => Page((page, list) =>
    {
        Put(list, "a", text: "₹5");
        var save = Files.Save;
        try
        {
            Files.Save = (_, name, _) => Path.Combine(_folder, name + ".csv");
            Click(Called(page, "Save"));
            Wait(() => Row(page, "Save to a file").Help == "Saved as What I said and did.csv");
            Assert.EndsWith(",₹5", File.ReadAllLines(Path.Combine(_folder, "What I said and did.csv"))[1]);
            Files.Save = (_, _, _) => _folder; // a folder can't be written to
            Click(Called(page, "Save"));
            Wait(() => Row(page, "Save to a file").Help.Contains("Windows doesn’t allow it there, or another program has it open.", StringComparison.Ordinal));
        }
        finally
        {
            Files.Save = save;
        }
    });

    [Fact]
    public void A_broken_file_is_said_at_the_top()
    {
        File.WriteAllText(File_, "not json\n");
        Page((page, _) => Wait(() => Look.All<Note>(page).Any(n => n.IsVisible && n.Text == "Your list could not be read, so it starts empty. The old file is kept as activity.jsonl.bad.")),
            saved: new AppSettings { KeepsActivity = true });
    }

    /// <summary>Then "Keep this list" is off, but the user has not turned it off.</summary>
    [Fact]
    public void Settings_that_can_not_be_read_do_not_delete_the_list()
    {
        File.WriteAllText(File_, "{\"id\":\"a\",\"at\":\"2026-12-24T09:00:00+05:30\",\"did\":\"Opened Word\",\"heard\":\"open word\"}\n");
        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{ not json");
        Page((page, _) =>
        {
            var keep = Look.All<CheckBox>(page).Single();
            Assert.False(keep.IsChecked);
            Assert.True(File.Exists(File_));
            Toggle(keep); // and it is all there again
            Wait(() => Rows(page).Count == 1);
            Assert.Equal("Opened Word", Rows(page)[0].Title);
        });
        Assert.True(File.Exists(File_));
    }

    [Fact]
    public void Ten_thousand_lines_do_not_hold_up_the_window() => Page((page, list) =>
    {
        for (var i = 0; i < 199; i++) Put(list, $"{i}");
        Wait(() => Rows(page).Count == 100);
        list.Keep(true, 90);
        list.Saved.Wait();
        list.Keep(true, 30); // reads nothing, but looks at each line
        for (var i = 200; i < 10_000; i++) Put(list, $"{i}", heard: i == 5000 ? "zebra" : "um");
        var longest = TimeSpan.Zero;
        Look.All<TextBox>(page).First().Text = "zebra";
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); Rows(page).Count != 1; watch.Restart())
        {
            Stage.Wait();
            longest = watch.Elapsed > longest ? watch.Elapsed : longest;
        }
        Assert.True(longest < TimeSpan.FromSeconds(1), $"{longest.TotalMilliseconds:0} ms");
    });

    private static List<SettingsRow> Rows(DependencyObject page) => [.. Look.All<SettingsRow>(page).Where(r => r.DataContext is ActivityRow)];

    private static SettingsRow Row(DependencyObject page, string title) => Look.All<SettingsRow>(page).Single(r => r.Title == title);

    private static List<string> Cards(DependencyObject page) => [.. Look.All<Card>(page).Select(c => c.Title ?? "").Where(t => t != "Your list, your choice")];

    private static void Wait(Func<bool> done) => LiveAppTests.Until(done);

    private static void Put(ActivityList list, string id, int days = 0, string did = "Did nothing", string heard = "um", string? text = null) =>
        list.Put(new ActivityEntry(id, new DateTimeOffset(DateTime.Today.AddDays(-days).AddMinutes(1)), did, heard, Text: text));

    // As a click, the space bar and "click keep this list" do it.
    internal static void Toggle(System.Windows.Controls.Primitives.ToggleButton box)
    {
        ((System.Windows.Automation.Provider.IToggleProvider)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(box).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
        Stage.Wait();
    }

    internal static void Asked(string question, string press, Action ask)
    {
        var show = Windows.ShowOnTop;
        var asked = 0;
        try
        {
            Windows.ShowOnTop = window => InWindow(window, () =>
            {
                asked++;
                Assert.Contains(Look.All<TextBlock>(window), t => t.Text == question);
                Assert.True(Called(window, "Cancel").IsDefault); // Enter does no harm
                Click(Called(window, press));
            });
            ask();
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
        Assert.Equal(1, asked);
    }

    private void Page(Action<Pages.SettingsPage, ActivityList> check, Action<SettingsFile>? opened = null, AppSettings? saved = null)
    {
        var files = new UserFiles(_folder);
        var path = Path.Combine(_folder, "settings.json");
        if (saved is not null)
        {
            var first = SettingsFile.Open(path);
            first.Save(saved);
            first.Saved.Wait();
        }
        var settings = SettingsFile.Open(path);
        opened?.Invoke(settings);
        Wpf.Run(() =>
        {
            var voice = new FakeVoice(VoiceState.Ready) { Activity = new RealActivity(files) };
            var window = new MainWindow(new MainView("settings/02-activity", new PretendApp(), voice, new LiveSettings(settings, voice)));
            using var errors = new WpfErrors();
            InWindow(window, () => check(Look.All<Pages.SettingsPage>(window.View).Single(), files.Activity));
            errors.AssertNone();
        });
        files.Saved.Wait();
        settings.Saved.Wait();
        files.Activity.Dispose();
    }
}
