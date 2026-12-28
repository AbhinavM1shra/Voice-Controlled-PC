using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Assistant.App.Screens;
using Assistant.Bar;
using VoicePc;
using VoicePc.Execution;
using VoicePc.Routing;
using VoicePc.Speech;
using OnScreen = Assistant.Bar.OnScreen;

namespace Assistant.App.Tests;

/// <summary>Stage 6, step 3: the cards under the bar: what they ask, for how long, where they are, and that an answer counts once.</summary>
public class BarCardTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);

    private static Asks Send(int question = 7, TimeSpan? lasts = null, OnScreen? place = null) =>
        new(MonoClock.Now, 70, question, AskWhy.Risky, "Click Send", lasts ?? Ten) { Button = "Send", App = "Mail", Heard = "click send", NeedsVoice = true, Place = place };

    /// <summary>As the feed says it: his sentence, and then our parts.</summary>
    private static void Ask(BarStage stage, Asks asks)
    {
        stage.Bar.Post(new PlanQueued(MonoClock.Now, asks.Question, asks.UtteranceId, [new PlanStepInfo(0, StepKind.Command, asks.Does, "invoke")], false));
        stage.Bar.Post(new UserNotice(MonoClock.Now, NoticeKind.Question, $"{asks.Does}? Say yes or no.") { UtteranceId = asks.UtteranceId, Duration = asks.Lasts });
        stage.Bar.Post(asks);
    }

    private static List<string> Texts(BarStage stage) => stage.See(c => c.Cards.Card is { } card ? Look.All<TextBlock>(card).Select(t => t.Text).Where(t => t.Length > 0).ToList() : []);

    private static void Click(BarStage stage, string words) => stage.See(c =>
    {
        Hands.Called(c.Cards.Card!, words).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return 0;
    });

    [Fact]
    public async Task A_yes_with_the_mouse_counts_once_and_only_for_that_question()
    {
        await using var stage = new BarStage();
        stage.Connect();
        Ask(stage, Send());
        Assert.Equal(["Send this?", "This clicks Send in Mail.", "Cancel", "Yes, send", "Closes in 10 seconds", "Say “yes” or “no”"], Texts(stage));
        Assert.Equal("Waiting for your yes", stage.Look.Title);
        var yes = stage.See(c => Hands.Called(c.Cards.Card!, "Yes, send"));
        stage.See(_ =>
        {
            // A double click.
            yes.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            yes.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            return 0;
        });
        await BarStage.Until(() => stage.Asked.Contains("yes to 7"));
        Assert.Empty(Texts(stage));
        Assert.NotEqual("Waiting for your yes", stage.Look.Title);
        await Task.Delay(100);
        Assert.Equal(["yes to 7"], stage.Asked);
    }

    [Fact]
    public async Task After_its_time_the_question_is_gone_and_a_click_does_nothing()
    {
        await using var stage = new BarStage();
        stage.Connect();
        Ask(stage, Send(lasts: TimeSpan.FromMilliseconds(500)));
        var no = stage.See(c => Hands.Called(c.Cards.Card!, "Cancel"));
        await BarStage.Until(() => Texts(stage).Count == 0);
        stage.See(_ =>
        {
            Assert.False(no.IsVisible); // nobody can click it any more
            return 0;
        });
        Assert.Empty(stage.Asked);
        Assert.Equal("Ready", stage.Look.Title);
    }

    [Fact]
    public async Task An_answer_by_voice_closes_it_and_the_next_question_is_another_card()
    {
        await using var stage = new BarStage();
        stage.Connect();
        Ask(stage, Send(7));
        stage.Bar.Post(new PlanFinished(MonoClock.Now, 7, PlanOutcome.Succeeded, null));
        stage.Bar.Post(new Did(MonoClock.Now, 70, DidKind.Done, "Clicked Send in Mail"));
        Assert.Empty(Texts(stage));
        Assert.Equal("Clicked Send in Mail", stage.Look.Title);
        Ask(stage, new Asks(MonoClock.Now, 71, 8, AskWhy.CloseWindow, "Close Notepad", Ten) { App = "Notepad", Heard = "close it" });
        Click(stage, "Keep it open");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["no to 8"]));
        // "Type it" is an answer of its own.
        Ask(stage, new Asks(MonoClock.Now, 72, 9, AskWhy.DoOrType, "Start numbered list", Ten) { Heard = "start a new numbered list" });
        Click(stage, "Type it");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["no to 8", "type 9"]));
    }

    [Fact]
    public async Task An_unclear_yes_asks_again_on_the_same_card_with_its_whole_time()
    {
        await using var stage = new BarStage();
        stage.Connect();
        var asks = Send() with { Time = MonoClock.Now - TimeSpan.FromSeconds(8) };
        Ask(stage, asks);
        Assert.Contains("Closes in 2 seconds", Texts(stage));
        var card = stage.See(c => c.Cards.Card);
        stage.Bar.Post(asks with { Time = MonoClock.Now, WasUnclear = true });
        Assert.Contains("That yes wasn’t clear enough. Say “yes” or “no”, or click a button.", Texts(stage));
        Assert.Contains("Closes in 10 seconds", Texts(stage));
        Assert.Same(card, stage.See(c => c.Cards.Card));
        Click(stage, "Yes, send");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["yes to 7"]));
    }

    [Fact]
    public async Task A_yes_that_came_too_late_can_be_asked_again()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Bar.Post(new AskedInVain(MonoClock.Now, 7, "Send"));
        Assert.Equal(["Send wasn’t clicked", "The screen changed after you were asked, so nothing was clicked.", "Close", "Ask me again"], Texts(stage));
        Click(stage, "Ask me again");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["ask 7 again"]));
        Assert.Empty(Texts(stage));
        stage.Bar.Post(new AskedInVain(MonoClock.Now, 8, "Send"));
        Click(stage, "Close");
        Assert.Empty(Texts(stage));
        Assert.Single(stage.Asked);
    }

    [Fact]
    public async Task The_lists_stay_open_until_they_are_closed_and_a_question_comes_before_them()
    {
        await using var stage = new BarStage();
        stage.Connect();
        // Said, it opens, too.
        var words = "what can I say";
        stage.Bar.Post(new CommandRoute(MonoClock.Now, 5, words, RecognitionMode.Command, RouteReason.CommandMode, words, new CommandMatch(CommandIds.WhatCanISay, PhraseTarget.Command, words, new Dictionary<string, string>()), 1));
        Assert.Equal(["What you can say", "In Command", "open <app>", "stop", "Stops whatever it’s doing"], Texts(stage));
        Assert.Equal("Here’s what you can say", stage.Look.Title);
        stage.Mode(RecognitionMode.Dictation);
        Assert.Contains("In Dictation", Texts(stage));
        Ask(stage, Send());
        Assert.Contains("Send this?", Texts(stage));
        stage.Bar.Post(new PlanFinished(MonoClock.Now, 7, PlanOutcome.Cancelled, null));
        Assert.Contains("What you can say", Texts(stage));
        stage.See(c =>
        {
            Look.All<Button>(c.Cards.Card!).Single(b => Hands.NameOf(b) == "Close").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            return 0;
        });
        Assert.Empty(Texts(stage));
        // Hidden with the bar, and not back with it.
        stage.Hover();
        stage.Press("What it heard");
        Assert.Contains("What it heard", Texts(stage));
        stage.Bar.Show(false);
        Assert.Empty(Texts(stage));
        stage.Bar.Show(true);
        Assert.Empty(Texts(stage));
    }

    /// <summary>Read again on 24 Dec 2026: the card said "It heard “”.", and its thumb down stood under "Type it", although it types nothing.</summary>
    [Fact]
    public async Task A_command_that_could_be_text_says_what_was_heard_and_how_to_answer()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Bar.Post(new CameraIs(MonoClock.Now, IsOn: true, Gestures: true, Points: false, TwoPeople: false, "") { Thumbs = true });
        Hear(stage, 72, "Bold that.");
        Ask(stage, new Asks(MonoClock.Now, 72, 9, AskWhy.DoOrType, "Bold that", Ten));
        var texts = Texts(stage);
        Assert.Contains("It heard “Bold that”.", texts);
        Assert.Contains("Say “yes” or “type that”", texts);
    }

    [Fact]
    public async Task What_it_heard_is_a_list_with_answers_and_without_secrets()
    {
        await using var stage = new BarStage();
        stage.Connect();
        Hear(stage, 1, "Open Notepad.", new Did(MonoClock.Now, 1, DidKind.Done, "Opened Notepad"));
        Hear(stage, 2, "click cent", new Did(MonoClock.Now, 2, DidKind.NotHeard, ""));
        // A question, and "yes".
        Hear(stage, 70, "click send");
        Ask(stage, Send());
        Final(stage, 71, "yes");
        stage.Bar.Post(new PlanFinished(MonoClock.Now, 7, PlanOutcome.Succeeded, null));
        stage.Bar.Post(new Did(MonoClock.Now, 70, DidKind.Done, "Clicked Send in Mail"));
        // Into a password box.
        stage.Bar.Post(new InFront(MonoClock.Now, "Bank", IsSecret: true));
        stage.Bar.Post(new UtteranceStarted(MonoClock.Now, 80, 0, default, default, default, default, false, RecognitionMode.Dictation, false));
        stage.Bar.Post(new TranscriptPartial(MonoClock.Now, 80, "my secret", default));
        Assert.DoesNotContain("secret", stage.Look.Small, StringComparison.Ordinal);
        Hear(stage, 80, "my secret words", new Did(MonoClock.Now, 80, DidKind.Typed, "Typed 3 words in Bank"));
        stage.Bar.Post(new InFront(MonoClock.Now, "Notepad"));
        // Asleep it hears others.
        stage.Mode(RecognitionMode.Sleep);
        Hear(stage, 81, "not for the PC");
        stage.Hover();
        stage.Press("What it heard");
        Assert.Equal(["What it heard", "“click send”, then “yes”", "Clicked Send in Mail", "“click cent”", "Didn’t catch that. Nothing was done", "“Open Notepad”", "Opened Notepad", "Cleared when you close Voice control."], Texts(stage));
        // "Forget everything" on the page Privacy.
        stage.Bar.Forget();
        Assert.Contains("Nothing yet.", Texts(stage));
    }

    [Fact]
    public async Task Without_the_chosen_microphone_it_says_so_and_goes_on()
    {
        await using var stage = new BarStage();
        stage.Connect();
        stage.Bar.Post(new AppNote(MonoClock.Now, AppNoteKind.MicrophoneGone) { Name = "Jabra Evolve" });
        Assert.Equal(["“Jabra Evolve” isn’t connected", "You usually use it. Everything else is fine.", "Wait for it", "Use this PC’s mic", "Closes by itself and uses this PC’s microphone."], Texts(stage));
        Click(stage, "Wait for it");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["WaitForMicrophone"]));
        Assert.Empty(Texts(stage));
        // It is there again before the user has said anything.
        stage.Bar.Post(new AppNote(MonoClock.Now, AppNoteKind.MicrophoneGone) { Name = "Jabra Evolve" });
        Assert.NotEmpty(Texts(stage));
        stage.Bar.Post(new AppNote(MonoClock.Now, AppNoteKind.MicrophoneBack));
        Assert.Empty(Texts(stage));
    }

    /// <summary>Read again on 24 Dec 2026: nobody without a mouse could get rid of a card that came by itself.</summary>
    [Fact]
    public void A_card_that_nobody_has_asked_for_goes_by_itself()
    {
        var stays = Cards.CardWindow.Stays;
        Cards.CardWindow.Stays = TimeSpan.FromMilliseconds(200);
        try
        {
            Wpf.Run(() =>
            {
                var gone = 0;
                var comes = new Cards.CardWindow(Cards.UpdateCards.Restart("1.3", () => { }), wasAsked: false);
                comes.Closed += (_, _) => gone++;
                comes.Show();
                LiveAppTests.Until(() => gone == 1);
            });
        }
        finally
        {
            Cards.CardWindow.Stays = stays;
        }
    }

    // ---- Where ---------------------------------------------------------------------------------------------------

    /// <summary>The line is around the button while it asks, the card is not over it, and it goes when the window moves.</summary>
    [Fact]
    public async Task The_button_it_asks_about_gets_a_line_until_its_window_moves()
    {
        var look = MainScreen.Look;
        MainScreen.Look = () => new MainScreen(0, 0, 1440, 900, 1);
        var (app, handle) = Wpf.Run(() =>
        {
            var window = new Window { Left = 100, Top = 60, Width = 1000, Height = 600, ShowActivated = false, WindowStyle = WindowStyle.None };
            window.Show();
            return (window, new WindowInteropHelper(window).Handle);
        });
        try
        {
            await using var stage = new BarStage();
            stage.Connect();
            // In the middle under the bar, where the card would be.
            Ask(stage, Send(place: new OnScreen(handle, 700, 120, 96, 36)));
            Assert.Contains("This clicks Send in Mail. The button is outlined on your screen.", Texts(stage));
            var (card, lines) = stage.See(c => (c.Cards.Window.OnScreen, c.Cards.Outlines.Windows.Count(w => w.IsVisible)));
            Assert.Equal(1, lines);
            Assert.False(card.IntersectsWith(new Rect(688, 108, 120, 60)), $"{card}");
            Assert.Equal(88, card.Top);
            Wpf.Run(() => app.Left += 40);
            await BarStage.Until(() => stage.See(c => !c.Cards.Outlines.AreShown));
            Assert.Contains("This clicks Send in Mail.", Texts(stage));
            // "Which one?" has no card, and a line around each.
            stage.Bar.Post(new PlanFinished(MonoClock.Now, 7, PlanOutcome.Cancelled, null));
            stage.Bar.Post(new WhichOne(MonoClock.Now, 72, "The Bold button or the Italic button?") { Places = [new(handle, 200, 200, 60, 30), new(handle, 300, 200, 60, 30)] });
            Assert.Equal((2, 0), stage.See(c => (c.Cards.Outlines.Windows.Count(w => w.IsVisible), Cards(c))));
            Wpf.Run(app.Close);
            await BarStage.Until(() => stage.See(c => c.Cards.Outlines.Windows.All(w => !w.IsVisible)));

            static int Cards(BarControl c) => c.Cards.Card is null ? 0 : 1;
        }
        finally
        {
            MainScreen.Look = look;
            Wpf.Run(app.Close);
        }
    }

    public static TheoryData<bool, double, double, double, double> Free => new()
    {
        // At the top: nothing in the way, and then something under the bar, at its left and right, and a low wide thing.
        { false, 0, 0, 0, 0 }, { false, 700, 120, 100, 40 }, { false, 500, 100, 60, 30 }, { false, 900, 200, 60, 30 }, { false, 100, 88, 1240, 60 },
        { true, 0, 0, 0, 0 }, { true, 700, 700, 100, 40 }, { true, 100, 760, 1240, 40 },
    };

    [Theory]
    [MemberData(nameof(Free))]
    public void A_card_is_by_the_bar_and_never_over_what_it_is_about(bool atBottom, double x, double y, double width, double height)
    {
        var (room, card, bar) = (new Size(1440, 900), new Size(400, 217), new Rect(440, atBottom ? 824 : 12, 560, 64));
        Rect[] keep = width > 0 ? [new(x, y, width, height)] : [];
        var at = new Rect(CardPlace.Of(card, room, bar, atBottom, keep), card);
        Assert.True(new Rect(room).Contains(at), $"{at}");
        Assert.All(keep, k => Assert.False(k.IntersectsWith(at), $"{at}"));
        Assert.False(bar.IntersectsWith(at));
        if (keep.Length == 0) Assert.Equal((520, atBottom ? 595 : 88), (at.X, at.Y));
    }

    [Fact]
    public void On_a_small_screen_a_card_stays_on_it() =>
        Assert.Equal(new Point(0, 0), CardPlace.Of(new Size(400, 900), new Size(380, 700), new Rect(0, 12, 380, 64), false, []));

    // ---- What it says -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AskWhy.Risky, "Click Delete", "Delete", "Delete this?", "Yes, delete")]
    [InlineData(AskWhy.Risky, "Click Pay now", "Pay now", "Click Pay now?", "Yes, click it")]
    [InlineData(AskWhy.Risky, "Press Ctrl+Enter", "", "Press Ctrl+Enter?", "Yes, press them")]
    [InlineData(AskWhy.CloseWindow, "Close Mail", "", "Close Mail?", "Yes, close it")]
    [InlineData(AskWhy.Quit, "Quit Voice control", "", "Quit Voice control?", "Yes, quit")]
    [InlineData(AskWhy.Unsure, "Open Notepad", "", "Open Notepad?", "Yes")]
    [InlineData(AskWhy.DidYouMean, "Bold that", "", "Did you mean “bold that”?", "Yes")]
    [InlineData(AskWhy.WrittenText, "Type 64 words", "", "Type this text?", "Yes, type it")]
    public void The_button_at_the_right_says_what_it_does(AskWhy why, string does, string button, string title, string yes)
    {
        var words = QuestionWords.Of(new Asks(default, 1, 1, why, does, Ten) { Button = button, App = "Mail", Heard = "something", Words = 64 }, isOutlined: false);
        Assert.Equal((title, yes), (words.Title, words.Yes));
        Assert.DoesNotContain("outlined", words.Text, StringComparison.Ordinal);
        if (why == AskWhy.Quit) Assert.Equal("The microphone and camera go off.", words.Text);
    }

    [Fact]
    public void It_promises_only_what_it_does()
    {
        var asks = new Asks(default, 1, 1, AskWhy.DoOrType, "Bold that", Ten) { Heard = "bold it" };
        Assert.Equal("", QuestionWords.Of(asks, false).Hint);
        Assert.NotEqual("", QuestionWords.Of(asks with { Learns = true }, false).Hint);
    }

    internal static void Final(BarStage stage, long id, string words)
    {
        var segment = new AudioSegment
        {
            Id = id, ActivationId = 1, Samples = [], StartSample = 0, StartTime = default, SpeechStart = default, SpeechEnd = default, PauseBefore = default, PauseAfter = default,
            EndReason = default, Trigger = default, ShiftHeld = false, Mode = RecognitionMode.Command, ContinuesPrevious = false, VoicedSpans = [], SpeechLevelDbfs = -30, PeakDbfs = -20, NoiseFloorDbfs = -60,
            EmittedAt = default,
        };
        stage.Bar.Post(new TranscriptFinal(MonoClock.Now, segment, new Transcript { Text = words, Confidence = 1, Model = "test" }));
    }

    private static void Hear(BarStage stage, long id, string words, Did? did = null)
    {
        Final(stage, id, words);
        stage.Bar.Post(new UtteranceRouted(MonoClock.Now, id, words, [new CommandRoute(MonoClock.Now, id, words, RecognitionMode.Command, RouteReason.CommandMode, words, null, 1)]));
        if (did is not null) stage.Bar.Post(did);
    }

    // ---- Step 5: what the app tells, and its own cards ---------------------------------------------------------------

    [Fact]
    public async Task What_the_app_tells_has_a_button_that_answers_it()
    {
        await using var stage = new BarStage();
        stage.Connect();
        void Tell(AppNoteKind kind, string name = "", string text = "", int percent = 0) => stage.Bar.Post(new AppNote(MonoClock.Now, kind) { Name = name, Text = text, Percent = percent });
        Tell(AppNoteKind.UpdateReady, "1.3");
        Assert.Equal(("Version 1.3 is ready", "It installs next time you start"), (stage.Look.Title, stage.Look.Small));
        stage.Press("Restart now");
        Tell(AppNoteKind.Message, "Dictation in Word has a problem", "A fix is on its way");
        stage.Press("OK");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["Restart", "Ok"]));
        Assert.Equal("Ready", stage.Look.Title);
        Tell(AppNoteKind.NotInstalled, "Face and hands");
        stage.Press("Add");
        await BarStage.Until(() => stage.Asked.SequenceEqual(["Restart", "Ok", "Add"]));
        // Somebody speaks, and it is over.
        Tell(AppNoteKind.UpdateReady, "1.3");
        stage.Hold(true);
        Assert.Equal("Listening", stage.Look.Title);
        stage.Hold(false);
        Tell(AppNoteKind.Updating, "1.3");
        Assert.Equal(("Updating to version 1.3", BarChip.Off, BarSign.Working), (stage.Look.Title, stage.Look.Chip, stage.Look.Sign));
    }

    /// <summary>The cards of stage 7 are windows of the app. They are where the bar's cards are, and a question goes beside them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_card_of_the_app_is_where_the_others_are_and_never_has_the_keyboard(bool atBottom)
    {
        var look = MainScreen.Look;
        MainScreen.Look = () => new MainScreen(0, 0, 1440, 852, 1);
        try
        {
            var (window, at) = Wpf.Run(() =>
            {
                var card = new Cards.CardWindow(Cards.UpdateCards.Restart("1.3", () => { }), wasAsked: false, atBottom);
                card.Show();
                Stage.Wait();
                return (card, card.At);
            });
            Wpf.Run(() =>
            {
                Assert.Equal((720, atBottom ? 764 : 88), (Math.Round(at.X + at.Width / 2), Math.Round(atBottom ? at.Bottom : at.Top)));
                Assert.Equal([], Look.All<UIElement>(window).Where(e => e.Focusable && e is Control).Select(e => e.GetType().Name));
                Assert.Equal(3, (int)Hands.SendMessage(new WindowInteropHelper(window).Handle, 0x21, 0, 0)); // clicked, it stays inactive
                Assert.False(window.IsActive);
            });
            await using var stage = new BarStage();
            stage.Connect();
            stage.Bar.Change(w => w with { AtBottom = atBottom, KeepFree = at });
            Ask(stage, Send());
            var question = stage.See(c => c.Cards.Window.OnScreen);
            Assert.False(question.IntersectsWith(at), $"{question} and {at}");
            stage.Bar.Change(w => w with { KeepFree = null });
            Assert.Equal(720, Math.Round(stage.See(c => c.Cards.Window.OnScreen) is var middle ? middle.X + middle.Width / 2 : 0));
            Wpf.Run(window.Close);
        }
        finally
        {
            MainScreen.Look = look;
        }
    }
}
