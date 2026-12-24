using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Assistant.App.Engine;
using Assistant.App.Saved;
using Assistant.Bar;
using Assistant.Theme;
using Assistant.Voice;

namespace Assistant.App.Tests;

/// <summary>Stage 6, step 6: the panel with the dictated words, and the card to change one.</summary>
public sealed class BarWordsTests : IAsyncLifetime
{
    private readonly Func<MainScreen> _look = MainScreen.Look;
    private readonly (Func<nint>, Action<nint>) _front = WordsPanel.Front;
    private readonly List<string> _asked = [];
    private readonly List<nint> _brought = [];
    private BarStage _stage = null!;
    private PanelAnswer _answer = PanelAnswer.Done;
    private Rect? _place;
    private IReadOnlyList<string> _suggestions = ["Rahul", "Raman"];

    public Task InitializeAsync()
    {
        MainScreen.Look = () => new MainScreen(0, 0, 1440, 900, 1);
        WordsPanel.Front = (() => 77, _brought.Add);
        _stage = new BarStage();
        _stage.Connect();
        _stage.Bar.Change(w => w with { WordButtons = Buttons });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _stage.DisposeAsync();
        (MainScreen.Look, WordsPanel.Front) = (_look, _front);
    }

    private PanelButtons Buttons => new()
    {
        Suggestions = (_, _) => _suggestions,
        Place = (_, _) => Task.FromResult(_place),
        Change = (id, index, to, misheard) =>
        {
            Ask($"{id}/{index} to {to ?? "nothing"}{(misheard ? " (misheard)" : "")}");
            return Task.FromResult(_answer);
        },
        Right = (id, index) => Ask($"{id}/{index} is right"),
        Close = () => Ask("close"),
    };

    private void Ask(string what)
    {
        lock (_asked) _asked.Add(what);
    }

    private async Task Asked(params string[] what)
    {
        await BarStage.Until(() =>
        {
            lock (_asked) return _asked.Count >= what.Length;
        });
        lock (_asked) Assert.Equal(what, _asked);
    }

    private static PanelText Text(int id, string words, bool canChange = true, params (string Word, Unsure Unsure)[] unsure) =>
        new(id, "Notepad", [.. words.Split(' ').Select((w, i) => new PanelWord(i, w, unsure.FirstOrDefault(u => u.Word == w).Unsure))], canChange);

    private static readonly PanelText Remind = Text(7, "Remind Ramon about it in room Buddha.", true, ("Ramon", Unsure.Yes), ("Buddha.", Unsure.Very));

    private void Show(params PanelText[] texts) => Show(new PanelFacts(texts, Marks: true, Learns: true));

    private void Show(PanelFacts? facts) => _stage.Bar.Change(w => w with { Words = facts });

    private T See<T>(Func<WordsPanel, T> look) => _stage.See(c => look(c.Words));

    private List<string> Words => See(p => Look.All<WordView>(p.Card.List).Select(w => Look.All<TextBlock>(w).Single().Text).ToList());

    private static readonly string[] Two = ["Remind Ramon about it in room Buddha."];

    private void Click(string name, bool inFix = false) => See(p =>
    {
        var where = inFix ? (DependencyObject)p.Fix! : p.Card;
        var button = Look.All<ButtonBase>(where).First(b => b.IsHitTestVisible && b.IsVisible && Hands.NameOf(b) == name);
        if (button is RadioButton choice) choice.IsChecked = true;
        else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return 0;
    });

    private Task FixIsOpen(bool open = true) => BarStage.Until(() => See(p => p.Fix is not null) == open);

    private async Task OpenFix()
    {
        Show(Remind);
        Click("Ramon, unsure");
        Click("Fix “Ramon”");
        await FixIsOpen();
    }

    [Fact]
    public void It_comes_with_the_first_words_at_the_right_and_goes_when_it_is_off()
    {
        Show();
        Assert.False(See(p => p.Window.IsVisible));
        Show(Remind);
        Assert.True(See(p => p.Window.IsVisible));
        Assert.Equal(new Point(1040, 88), See(p => p.Window.OnScreen.TopLeft));
        Show((PanelFacts?)null);
        Assert.False(See(p => p.Window.IsVisible));
        // Nothing that was said stays in a window that nobody sees.
        Assert.Empty(Words);

        // Just turned on it is there, so that one sees what it does.
        Show(new PanelFacts([], true, true, ShowsEmpty: true));
        Assert.True(See(p => p.Window.IsVisible));
        Assert.Contains("What you dictate shows up here.", See(p => Look.All<TextBlock>(p.Card).Select(t => t.Text).ToList()));
    }

    [Fact]
    public void It_stays_when_the_bar_is_hidden()
    {
        Show(Remind);
        _stage.Bar.Show(false);
        Assert.Equal((false, true), _stage.See(c => (c.Window.IsVisible, c.Words.Window.IsVisible)));
    }

    [Fact]
    public void The_newest_is_first_and_the_three_choices_say_which_are_there()
    {
        Show([.. Enumerable.Range(1, 8).Select(i => Text(i, $"number {i}", true, i == 2 ? ("2", Unsure.Yes) : default))]);
        Assert.Equal(["number", "8", "number", "7", "number", "6", "number", "5", "number", "4"], Words);
        Click("All");
        Assert.Equal(16, Words.Count);
        Click("Unsure only");
        Assert.Equal(["number", "2"], Words);
        Show(Text(1, "All sure"));
        Assert.Empty(Words);
        Assert.Contains("No unsure words.", See(p => Look.All<TextBlock>(p.Card).Select(t => t.Text).ToList()));
        Click("Recent");
        Assert.Equal(["All", "sure"], Words);
    }

    [Fact]
    public void Unsure_words_have_a_dotted_line_and_very_unsure_ones_a_solid_one_and_without_marks_none_has()
    {
        Show(Remind);
        Assert.Equal(["Ramon True", "Buddha. False"], Marks());
        Assert.Equal(Visibility.Visible, See(p => p.Card.Key.Visibility));
        Show(new PanelFacts([Remind], Marks: false, Learns: true));
        Assert.Empty(Marks());
        Assert.Equal(Visibility.Collapsed, See(p => p.Card.Key.Visibility));
        Click("Ramon");
        Assert.DoesNotContain("“Ramon” is right", Names());

        List<string> Marks() => See(p => Look.All<WordView>(p.Card.List).Where(w => Look.All<MarkLine>(w).Any()).Select(w => $"{Look.All<TextBlock>(w).Single().Text} {Look.All<MarkLine>(w).Single().IsDotted}").ToList());
    }

    private List<string> Names() => See(p => Look.All<ButtonBase>(p.Card).Where(b => b.IsVisible).Select(Hands.NameOf).ToList());

    [Fact]
    public async Task The_buttons_are_for_the_word_that_was_clicked()
    {
        Show(Remind, Text(8, "And more"));
        Assert.DoesNotContain(Names(), n => n.StartsWith("Fix", StringComparison.Ordinal));
        Click("Ramon, unsure");
        Assert.Equal(["Fix “Ramon”", "Remove “Ramon”", "“Ramon” is right"], Names().Where(n => n.Contains("“Ramon”", StringComparison.Ordinal)));
        // A word that was sure has nothing to say yes to.
        Click("more");
        Assert.Equal(["Fix “more”", "Remove “more”"], Names().Where(n => n.Contains('“', StringComparison.Ordinal)));
        Click("more");
        Assert.DoesNotContain(Names(), n => n.Contains('“', StringComparison.Ordinal));

        Click("Buddha., very unsure");
        Click("“Buddha” is right");
        await Asked("7/6 is right");
        Click("Remove “Buddha”");
        await Asked("7/6 is right", "7/6 to nothing");
        await BarStage.Until(() => See(p => p.Card.Chosen) is null);
        Click("Close");
        await Asked("7/6 is right", "7/6 to nothing", "close");
    }

    [Theory]
    [InlineData("Moved", "The text there is different now, so nothing was changed.")]
    [InlineData("NotInFront", "Click into your text in Notepad first, and then try again.")]
    [InlineData("NotNow", "Not now: it’s paused, or it waits for your answer.")]
    [InlineData("Failed", "That didn’t work. Please change it in Notepad.")]
    public async Task What_did_not_work_is_said_there(string answer, string words)
    {
        _answer = Enum.Parse<PanelAnswer>(answer);
        Show(Remind);
        Click("Ramon, unsure");
        Click("Remove “Ramon”");
        await BarStage.Until(() => See(p => Look.All<TextBlock>(p.Card).Any(t => t.Text == words)));
        // The next click is a new try.
        Click("about");
        Assert.DoesNotContain(words, See(p => Look.All<TextBlock>(p.Card).Select(t => t.Text).ToList()));
    }

    [Fact]
    public void Words_that_are_not_followed_any_more_can_only_be_read()
    {
        Show(Text(1, "Old words", canChange: false, ("Old", Unsure.Yes)));
        Click("Old, unsure");
        Assert.Equal(["“Old” is right"], Names().Where(n => n.Contains('“', StringComparison.Ordinal)));
        Assert.Contains(See(p => Look.All<TextBlock>(p.Card).Select(t => t.Text).ToList()), t => t.StartsWith("This can’t be changed from here", StringComparison.Ordinal));
    }

    // ---- The card ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_suggestion_changes_the_word_and_says_that_it_was_misheard()
    {
        // Changed their mind: a second click on the word closes it, and nothing is changed.
        await OpenFix();
        Click("Ramon, unsure");
        await FixIsOpen(false);
        await OpenFix();
        Assert.Contains("Change “Ramon” to", See(p => Look.All<TextBlock>(p.Fix!).Select(t => t.Text).ToList()));
        Click("Raman", inFix: true);
        await Asked("7/1 to Raman (misheard)");
        Assert.Null(See(p => p.Fix));
        Assert.Empty(_brought); // it never had the keyboard
    }

    [Fact]
    public async Task A_change_of_mind_is_not_a_mishearing()
    {
        await OpenFix();
        Click("I changed my mind", inFix: true);
        Click("Rahul", inFix: true);
        await Asked("7/1 to Rahul");
    }

    [Fact]
    public async Task Only_the_box_takes_the_keyboard_after_a_click_and_gives_it_back()
    {
        await OpenFix();
        Assert.Equal([], See(p => Look.All<UIElement>(p.Fix!).Where(e => e.Focusable).Select(e => e.GetType().Name).ToList()));
        Assert.Equal((3, 3), See(p => (Clicked(p.Window), Clicked(p.FixWindow)))); // a click leaves them inactive

        ClickIntoTheBox();
        Assert.True(See(p => p.HasTheKeyboard));
        Assert.Equal([See(p => p.FixWindow.Handle)], _brought);
        Assert.NotEqual(3, See(p => Clicked(p.FixWindow)));
        Assert.Equal(3, See(p => Clicked(p.Window)));

        See(p => p.Fix!.Field.Text = " Raunak ");
        Click("Change it", inFix: true);
        await Asked("7/1 to Raunak (misheard)");
        // First the user's window is in front again, and then the word is changed there.
        Assert.Equal(77, _brought[^1]);
        Assert.Equal((false, true), See(p => (p.HasTheKeyboard, p.Fix is null)));
        Assert.Equal(3, See(p => Clicked(p.FixWindow)));

        static int Clicked(Window window) => (int)Hands.SendMessage(new WindowInteropHelper(window).Handle, 0x21, 0, 0);
    }

    private void ClickIntoTheBox() => See(p =>
    {
        p.Fix!.Field.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        return 0;
    });

    [Fact]
    public async Task Closing_gives_the_keyboard_back_too()
    {
        await OpenFix();
        ClickIntoTheBox();
        Show((PanelFacts?)null);
        Assert.Equal((false, true), See(p => (p.HasTheKeyboard, p.Fix is null)));
        Assert.Equal(77, _brought[^1]);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Without_suggestions_there_is_the_box_and_without_learning_no_reason()
    {
        _suggestions = [];
        Show(new PanelFacts([Remind], Marks: true, Learns: false));
        Click("Ramon, unsure");
        Click("Fix “Ramon”");
        await FixIsOpen();
        Assert.Equal((Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed), See(p => (p.Fix!.Choices.Visibility, p.Fix.Reason.Visibility, p.Fix.ChangeButton.Visibility)));
        Click("Remove it", inFix: true);
        await Asked("7/1 to nothing (misheard)");
    }

    [Fact]
    public async Task It_closes_when_the_word_is_gone()
    {
        await OpenFix();
        Show(Text(8, "Other words"));
        Assert.Null(See(p => p.Fix));
    }

    [Fact]
    public async Task The_card_is_under_its_word()
    {
        _place = new Rect(208, 204, 50, 24);
        await OpenFix();
        Assert.Equal(new Point(204, 240), See(p => p.FixWindow.OnScreen.TopLeft));
    }

    [Theory]
    [InlineData(1100, 200, 50, 24, 708, 236)] // it would be under the panel: beside it
    [InlineData(100, 860, 50, 24, 96, 488)] // no room below: above
    [InlineData(-1, 0, 0, 0, 708, 88)] // nobody knows where: beside the panel
    public void The_card_covers_neither_the_word_nor_the_panel(double x, double y, double width, double height, double left, double top)
    {
        var card = new Size(320, 360);
        var at = WordsPanel.FixPlace(card, new Size(1440, 900), x < 0 ? null : new Rect(x, y, width, height), new Rect(1040, 88, 360, 390));
        Assert.Equal(new Point(left, top), at);
    }

    [Fact]
    public void Its_windows_are_not_active_and_nothing_in_them_can_be()
    {
        Show(Remind);
        Click("Ramon, unsure");
        Assert.Equal([], See(p => Look.All<UIElement>(p.Card).Where(e => e.Focusable).Select(e => e.GetType().Name).ToList()));
        Assert.False(See(p => p.Window.IsActive));
    }

    [Fact]
    public void A_long_list_scrolls_and_the_panel_stays_on_the_screen()
    {
        MainScreen.Look = () => new MainScreen(0, 0, 1280, 640, 1);
        Show([.. Enumerable.Range(1, 60).Select(i => Text(i, $"This is a longer sentence with the number {i} in it, so that it takes two lines"))]);
        Click("All");
        var (panel, scrolls) = See(p =>
        {
            p.Window.UpdateLayout();
            p.Window.Place();
            return (p.Window.OnScreen, p.Card.List.Scroll!.ScrollableHeight);
        });
        Assert.InRange(panel.Bottom, 300, 640);
        Assert.True(scrolls > 500);
        // Only the rows that can be seen are there, or a long day of dictating would take hundreds of megabytes.
        Assert.InRange(See(p => Look.All<WordView>(p.Card.List).Count()), 30, 400);
        See(p =>
        {
            p.Card.List.Scroll!.ScrollToEnd();
            p.Window.UpdateLayout();
            return 0;
        });
        Assert.Contains("1", See(p => Look.All<WordView>(p.Card.List).Select(w => Look.All<TextBlock>(w).Single().Text).ToList()));
    }
}

/// <summary>The two switches of the page Dictation, and the way from there to the documents and the panel.</summary>
public sealed class WordsSettingsTests
{
    [Fact]
    public void The_switches_are_off_at_first_and_are_kept() => Wpf.Run(() =>
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("words").FullName, "settings.json");
        var file = SettingsFile.Open(path);
        var voice = new FakeVoice(VoiceState.Ready);
        var shown = new LiveSettings(file, voice).Shown;
        Assert.Equal((false, false, ""), (shown.ShowPanel.IsOn, shown.MarkUnsure.IsOn, voice.Words));

        shown.MarkUnsure.IsOn = true;
        Assert.Equal("marks", voice.Words);
        shown.ShowPanel.IsOn = true; // just turned on it is there before anything was dictated
        Assert.Equal("panel marks empty", voice.Words);
        file.Saved.Wait();

        var next = new FakeVoice(VoiceState.Ready);
        var again = new LiveSettings(SettingsFile.Open(path), next).Shown;
        Assert.Equal((true, true, "panel marks"), (again.ShowPanel.IsOn, again.MarkUnsure.IsOn, next.Words));

        // Its ✕ is the same as the switch.
        next.ClosePanel();
        LiveAppTests.Until(() => !again.ShowPanel.IsOn);
        Assert.Equal("marks", next.Words);
    });

    [Fact]
    public async Task What_was_dictated_gets_to_the_panel_and_goes_with_it()
    {
        await using var bar = new OwnBar(new AppSettings());
        BarWishes wishes = new();
        // Before there is a bar, what it is to show waits in its wishes.
        BarWishes Now()
        {
            bar.Change(w => wishes = w);
            return wishes;
        }
        using var text = new DictatedText(() => new NoDocument(), () => ([], []), new Contracts.SystemClock());
        var panel = new OwnPanel(text, bar);
        Assert.Null(Now().Words);
        panel.Use(panel: true, marks: true, showsEmpty: true);
        Assert.Equal((0, true, true, true), (Now().Words!.Texts.Count, Now().Words!.Marks, Now().Words!.Learns, Now().Words!.ShowsEmpty));

        await text.BeforeAsync(5);
        text.After(() => Said("Ask Ramon Buddha.", Contracts.Doubt.None, Contracts.Doubt.Yellow, Contracts.Doubt.Red));
        await BarStage.Until(() => Now().Words!.Texts.Count == 1);
        var said = Now().Words!.Texts[0];
        Assert.Equal(("Notepad", false), (said.App, said.CanChange)); // there is no document here
        Assert.Equal([Unsure.No, Unsure.Yes, Unsure.Very], said.Words.Select(w => w.Unsure));
        Now().WordButtons!.Right(said.Id, 1);
        await BarStage.Until(() => Now().Words!.Texts[0].Words[1].Unsure == Unsure.No);
        Assert.Equal(PanelAnswer.NotNow, await Now().WordButtons!.Change(said.Id, 1, "Raman", true)); // no engine runs

        panel.Learns(false);
        Assert.False(Now().Words!.Learns);
        var closed = false;
        panel.ClosedByUser += () => closed = true;
        Now().WordButtons!.Close();
        Assert.True(closed);
        panel.Use(panel: false, marks: true, showsEmpty: false);
        Assert.Null(Now().Words);
        Assert.Empty(text.All);
    }

    private static Contracts.FeedbackUtterance Said(string text, params Contracts.Doubt[] doubts) => new()
    {
        TMs = 1, Session = "", UtteranceId = 1, IntentId = 1, App = new Contracts.FeedbackApp("notepad", "Notepad"), EndReason = Contracts.EndReason.Silence, Confidence = 0.5, Heard = [], TypedText = text,
        Typed = [.. text.Split(' ').Select((w, i) => new Contracts.FeedbackTypedWord(w, [i], 0.5, doubts[i], false))], Dropped = [], BoostedText = null, UnboostedText = null, UnboostedMs = null,
        Status = Contracts.ActionStatus.Done,
    };

    private sealed class NoDocument : Feedback.IDocumentText
    {
        public Feedback.DocumentRead? ReadFocused() => null;
        public string? Read(object element) => null;
        public bool Select(object element, int start, string expected) => false;
        public (int Start, string Text)? Selection(object element) => null;
        public nint Foreground() => 1;
    }
}
