using System.Windows;
using Assistant.App.Screens;
using Assistant.Bar;
using Assistant.Theme;
using VoicePc;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Speech;
using BarState = VoicePc.Feedback.BarState;

namespace Assistant.App.Tests;

/// <summary>Stage 6, step 2: the table from what happens to what the bar shows. Every row looks and reads as in the design's sheet.</summary>
public class BarTableTests
{
    /// <summary>A later stage: Windows' permission messages.</summary>
    private static readonly string[] NotBuilt = ["App asks", "Windows asks", "Needs a password", "Permission given", "Permission refused"];

    /// <summary>What we say in place of the design's words, because those would not be true here.</summary>
    private static readonly Dictionary<string, string> Ours = new()
    {
        // Paused, it still listens for "wake up", and a double tap doesn't wake it.
        ["It isn’t listening. Tap Right Shift twice to carry on"] = "Say “wake up” or press this sign to carry on",
        // There is no such command.
        ["Say “add it”, or find it in Features"] = "You can add it in Features",
        // The microphone by its name: it need not be a headset.
        ["Your headset isn’t connected"] = "“Headset” isn’t connected",
    };

    private static List<(string State, bool Dark, List<LayoutItem> Items)> Design { get; } = Read();

    public static TheoryData<string> States => [.. Design.Where(d => !d.Dark && !NotBuilt.Contains(d.State)).Select(d => d.State)];

    [Fact]
    public void Every_state_of_the_sheet_is_there_but_the_five_about_permissions()
    {
        Assert.Equal(48, Design.Count(d => !d.Dark));
        Assert.Equal(Design.Where(d => !d.Dark).Select(d => d.State).Except(NotBuilt).Order(StringComparer.Ordinal), BarExamples.All(AppInfo.Name).Select(e => e.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(States))]
    public void A_state_is_like_the_design(string state) => Wpf.Run(() =>
    {
        using var stage = Hands.Open("controls/11-status-bar");
        foreach (var (_, dark, items) in Design.Where(d => d.State == state))
        {
            var colors = ThemeManager.Load(dark ? ColorSet.Dark : ColorSet.Light);
            var ours = items.Select(i => i.IsText && Ours.TryGetValue(i.Name, out var words) ? i with { Name = words } : i).ToList();
            // "Paused" keeps its own chip: it does hear "wake up". And without the chosen microphone it goes on with another one.
            if (state is "Paused" or "Microphone changed") ours = [.. ours.Where(i => i.Control != "Chip" && i.Name != "Off")];
            Assert.Equal([], Look.Differences(stage.View, ours, _ => colors));
        }
    });

    /// <summary>27 Dec 2026: for two hours of a test longer requests were off, and the bar only said that it was not a command.</summary>
    [Theory]
    [InlineData(LongerRequests.Off, "Longer requests are off. Turn them on in Features", true)]
    [InlineData(LongerRequests.GettingReady, "Longer requests are getting ready. I’ll do it in a moment", false)]
    [InlineData(LongerRequests.DontWork, "Longer requests don’t work now: their model doesn’t answer", false)]
    [InlineData(LongerRequests.Work, "Say “type that” to type it", false)]
    public void What_only_the_model_would_understand_says_why_it_was_not_asked(LongerRequests longer, string small, bool hasButton)
    {
        var look = BarTable.Look(Ready, new BarFacts { News = new Did(T0, 1, DidKind.NotACommand, "That’s not a command") { Name = "make it bolder", Why = "Say “type that” to type it", Longer = longer } });
        Assert.Equal((small, hasButton), (look.Small, look.Button is { Does: BarAct.Add }));
        Assert.StartsWith("“make it bolder” is not a", look.Title);
    }

    /// <summary>28 Dec 2026: the bar went from "is not a command" to the reason, and its list kept the first.</summary>
    [Fact]
    public void Why_nothing_was_done_is_on_the_bar_and_in_its_list()
    {
        var memory = new BarMemory();
        memory.Apply(new VoicePc.Routing.UtteranceRouted(T0, 1, "Click bookmarks.", []), T0);
        memory.Apply(new UserNotice(T0, NoticeKind.Warning, "Couldn’t find that on the screen. Heard “Click bookmarks”. Try “show numbers”."), T0, newHint: true);
        memory.Apply(new Did(T0, 1, DidKind.NothingDone, "Couldn’t find that on the screen") { Why = "Heard “Click bookmarks”. Try “show numbers”" }, T0);
        var look = BarTable.Look(Ready, memory.Now);
        Assert.Equal(("Couldn’t find that on the screen", "Heard “Click bookmarks”. Try “show numbers”", BarSign.Warning), (look.Title, look.Small, look.Sign));
        Assert.Equal(("Couldn’t find that on the screen", HeardKind.NotCaught), (memory.Now.Lines[0].Outcome, memory.Now.Lines[0].Kind));
    }

    /// <summary>27 Dec 2026: the camera was off for six minutes, and the bar looked as always.</summary>
    [Fact]
    public void While_the_camera_is_off_the_bar_says_so()
    {
        var memory = new BarMemory();
        Assert.DoesNotContain("camera", BarTable.Look(Ready, memory.Now).Small); // it was never on: then nobody misses it
        memory.Apply(new CameraIs(T0, IsOn: true, Gestures: true, Points: false, TwoPeople: false), T0);
        Assert.DoesNotContain("The camera is off", BarTable.Look(Ready, memory.Now).Small);
        memory.Apply(new CameraIs(T0, IsOn: false, Gestures: false, Points: false, TwoPeople: false), T0);
        Assert.Equal("The camera is off. Say “camera on”", BarTable.Look(Ready, memory.Now).Small);
        Assert.Equal("The camera is off. Say “camera on”", BarTable.Look(Ready with { Mic = MicState.Listening, HandsFree = true }, memory.Now).Small);
        // Another start, for example because face and hands were turned off in the settings.
        memory.Restart();
        Assert.DoesNotContain("camera", BarTable.Look(Ready, memory.Now).Small);
    }

    /// <summary>The model takes half a minute to load: as long as that is so the bar says it, wherever it would say how to begin.</summary>
    [Fact]
    public void While_the_model_loads_the_bar_says_so()
    {
        var memory = new BarMemory();
        memory.Apply(new LongerRequestsAre(T0, LongerRequests.GettingReady), T0);
        Assert.Contains("Longer requests are getting ready", BarTable.Look(Ready, memory.Now).Small);
        Assert.Contains("Longer requests are getting ready", BarTable.Look(Ready with { Mic = MicState.Listening, HandsFree = true }, memory.Now).Small);
        memory.Apply(new LongerRequestsAre(T0, LongerRequests.Work), T0);
        Assert.DoesNotContain("Longer requests", BarTable.Look(Ready, memory.Now).Small);
    }

    private static List<(string, bool, List<LayoutItem>)> Read()
    {
        var all = new List<(string, bool, List<LayoutItem>)>();
        foreach (var item in LayoutFile.Read("controls/11-status-bar"))
        {
            if (item.Depth == 1) all.Add((item.Name["State=".Length..item.Name.IndexOf(',')], item.Name.Contains("Theme=Dark", StringComparison.Ordinal), []));
            else if (item.Depth > 1) all[^1].Item3.Add(item);
        }
        return all;
    }

    // ---- What comes first --------------------------------------------------------------------------------------

    private static readonly TimeSpan T0 = TimeSpan.FromMinutes(1);
    private static readonly BarState Ready = new() { Mic = MicState.Ready, Mode = RecognitionMode.Command };
    private static readonly BarFacts Facts = new() { AppName = "Voice control" };
    private static readonly Did Done = new(T0, 1, DidKind.Done, "Clicked Send in Mail");

    private static string Title(BarState s, BarFacts f) => BarTable.Look(s, f).Title;

    [Fact]
    public void What_the_user_must_know_or_answer_comes_first()
    {
        var question = Ready with { Hint = new(NoticeKind.Question, "Click Send? Say yes or no.") };
        Assert.Equal("Waiting for your yes", Title(question, Facts with { News = Done, Numbers = NumbersShown.Numbers }));
        // Somebody answers without the key: the question stays. With the key it shows that it listens.
        Assert.Equal("Waiting for your yes", Title(question with { Mic = MicState.Hearing, HandsFree = true }, Facts));
        Assert.Equal("Listening", Title(question with { Mic = MicState.Hearing, TalkKeyHeld = true }, Facts));
        Assert.Equal("No microphone found", Title(question with { Problem = "No microphone found" }, Facts));
        Assert.Equal("Starting", Title(question with { Problem = "No microphone found" }, Facts with { Phase = BarPhase.Starting }));
        // While it is being checked it works as always.
        var checking = Facts with { Phase = BarPhase.Checking };
        Assert.Equal(("Checking everything works", "Waiting for your yes", "Listening"), (Title(Ready, checking), Title(question, checking), Title(Ready with { TalkKeyHeld = true }, checking)));
    }

    [Fact]
    public void Speaking_is_shown_at_once_and_what_was_told_waits()
    {
        Assert.Equal("Clicked Send in Mail", Title(Ready, Facts with { News = Done }));
        Assert.Equal("Listening", Title(Ready with { Mic = MicState.Hearing }, Facts with { News = Done }));
        Assert.Equal("open notep", BarTable.Look(Ready with { Mic = MicState.Hearing, Caption = new(CaptionKind.Live, "open notep", [], 1) }, Facts).Small);
        // Hands-free it always listens: then the news is what there is to see.
        Assert.Equal("Clicked Send in Mail", Title(Ready with { Mic = MicState.Listening, HandsFree = true }, Facts with { News = Done }));
    }

    [Fact]
    public void What_a_gesture_does_never_says_working()
    {
        var acting = Ready with { Now = new("Scroll down", StepKind.Command, StepStatus.Running, 1, 1, false), CanStop = true };
        Assert.Equal("Ready", Title(acting, Facts));
        var said = BarTable.Look(acting, Facts with { Heard = "scroll down" });
        Assert.Equal(("Working on it", "Heard “scroll down”", null), (said.Title, said.Small, said.Button));
        Assert.Equal("Stop", BarTable.Look(acting, Facts with { Heard = "scroll down", IsLong = true }).Button!.Words);
    }

    /// <summary>28 Dec 2026: "Paused" is for when it doesn't listen; a request that waits for "continue" is something else.</summary>
    [Fact]
    public void A_paused_request_is_told_from_paused_listening()
    {
        var look = BarTable.Look(Ready with { Hint = new(NoticeKind.Info, Voice.BarFeed.Paused) }, Facts with { HintIsNews = true });
        Assert.Equal(("Your request is paused", "Say “continue” to carry on"), (look.Title, look.Small));
        Assert.Equal("Your request is paused: you took control", BarTable.Look(Ready with { Hint = new(NoticeKind.Warning, Voice.BarFeed.PausedByYou) }, Facts with { HintIsNews = true }).Title);
    }

    [Fact]
    public void His_hints_are_shown_while_they_are_the_newest()
    {
        var hint = Ready with { Hint = new(NoticeKind.Warning, "Stopped: you took control.") };
        Assert.Equal("Ready", Title(hint, Facts));
        Assert.Equal(("Stopped: you took control", BarSign.Warning), (BarTable.Look(hint, Facts with { HintIsNews = true }).Title, BarTable.Look(hint, Facts with { HintIsNews = true }).Sign));
        var two = BarTable.Look(Ready with { Hint = new(NoticeKind.Info, "Didn't get that, so nothing was done. Try saying it another way.") }, Facts with { HintIsNews = true });
        Assert.Equal(("Didn't get that, so nothing was done", "Try saying it another way"), (two.Title, two.Small));
        // Asleep it hears others speak, and has nothing to say about that.
        var asleep = Ready with { Mic = MicState.Sleeping, Mode = RecognitionMode.Sleep, Hint = new(NoticeKind.Info, "Sleeping. Say “wake up” to continue.") };
        Assert.Equal("Asleep", Title(asleep, Facts with { HintIsNews = true }));
    }

    /// <summary>Read again on 24 Dec 2026: "Say “wake up”" alone did nothing for whoever holds the key to speak, and that is how it is at first.</summary>
    [Fact]
    public void How_to_wake_it_is_true_with_and_without_hands_free()
    {
        var asleep = Ready with { Mic = MicState.Sleeping, Mode = RecognitionMode.Sleep };
        Assert.Equal("Hold Right Shift and say “wake up” to start again", BarTable.Look(asleep, Facts).Small);
        Assert.Equal("Say “wake up” to start again", BarTable.Look(asleep with { HandsFree = true }, Facts).Small);
        Assert.Equal("Hold Right Shift and say “wake up” or press this sign to carry on", BarTable.Look(asleep, Facts with { PausedByHand = true }).Small);
    }

    [Fact]
    public void No_word_that_was_said_at_a_password_box_is_shown()
    {
        var secret = Facts with { IsSecret = true };
        var look = BarTable.Look(Ready, secret with { News = new Did(T0, 1, DidKind.NotACommand, "That’s not a command") });
        Assert.Equal("That’s not a command", look.Title);
        Assert.Equal("Spelling", Title(Ready with { Mode = RecognitionMode.Spelling, Spelling = "hunter2" }, secret));
        Assert.Contains("hunter2", Title(Ready with { Mode = RecognitionMode.Spelling, Spelling = "hunter2" }, Facts));
    }

    [Fact]
    public void The_chip_is_the_mode_and_the_sign_says_what_a_click_does()
    {
        var camera = new CameraIs(T0, IsOn: true, Gestures: true, Points: true, TwoPeople: false, "");
        Assert.Equal(BarChip.Pointing, BarTable.Look(Ready, Facts with { Camera = camera }).Chip);
        Assert.Equal(BarChip.Dictation, BarTable.Look(Ready with { Mode = RecognitionMode.Dictation }, Facts with { Camera = camera }).Chip);
        Assert.Equal("Say “click this” to click", BarTable.Look(Ready, Facts with { Camera = camera }).Small);
        Assert.Equal(("Turn hands-free on", "Turn hands-free off"), (BarTable.Look(Ready, Facts).Press, BarTable.Look(Ready with { Mic = MicState.Listening, HandsFree = true }, Facts).Press));
        Assert.Null(BarTable.Look(Ready, Facts with { News = Done }).Press);
        Assert.Equal("Wake up", BarTable.Look(Ready with { Mic = MicState.Sleeping, Mode = RecognitionMode.Sleep }, Facts).Press);
        Assert.Null(BarTable.Look(Ready, Facts with { Phase = BarPhase.Starting }).Press);
    }

    [Fact]
    public void A_fix_can_only_be_undone_when_it_can()
    {
        Assert.Null(BarTable.Look(Ready, Facts with { News = new WordFixed(T0, "Ramon", "Rahul", Learnt: true) }).Button);
        Assert.Null(BarTable.Look(Ready, Facts with { News = new Did(T0, 1, DidKind.Typed, "Typed 1 word in Mail") }).Button);
        Assert.Equal("", BarTable.Look(Ready, Facts with { News = new WordFixed(T0, "Ramon", "Rahul", Learnt: false) }).Small);
        // On the panel a word can also be taken out, and that can be taken back.
        Assert.Equal(("Removed “Ramon”", BarAct.UndoFix), (BarTable.Look(Ready, Facts with { News = new WordFixed(T0, "Ramon", "", Learnt: false) { CanUndo = true } }) is var gone ? gone.Title : "", gone.Button!.Does));
        Assert.Equal("“Ramon” is back", BarTable.Look(Ready, Facts with { News = new WordFixed(T0, "", "Ramon", Learnt: false) }).Title);
    }

    // ---- Over time ---------------------------------------------------------------------------------------------

    [Fact]
    public void News_is_over_after_a_few_seconds_or_when_somebody_speaks()
    {
        var memory = new BarMemory();
        memory.Apply(Done, T0);
        Assert.False(memory.Tick(T0 + TimeSpan.FromSeconds(5)));
        Assert.True(memory.Tick(T0 + TimeSpan.FromSeconds(6)));
        Assert.Null(memory.Now.News);
        memory.Apply(Done, T0);
        memory.Apply(new UtteranceStarted(T0, 2, 0, T0, T0, T0, default, false, RecognitionMode.Command, false), T0);
        Assert.Null(memory.Now.News);
        // The newest wins, whether it is ours or a hint of his.
        memory.Apply(Done, T0);
        memory.Apply(new UserNotice(T0, NoticeKind.Warning, "Something"), T0, newHint: true);
        Assert.Equal((null, true), (memory.Now.News, memory.Now.HintIsNews));
        memory.Apply(Done, T0);
        Assert.Equal((Done, false), (memory.Now.News, memory.Now.HintIsNews));
    }

    [Fact]
    public void A_longer_request_shows_its_steps_until_it_is_over()
    {
        var memory = new BarMemory();
        memory.Apply(new Steps(T0, 1, ["Open Mail", "Click Send"], 0), T0);
        Assert.Equal(("Step 1 of 2: Open Mail", "Next: Click Send"), Lines());
        memory.Apply(new Steps(T0, 1, ["Open Mail", "Click Send"], 1), T0);
        Assert.Equal(("Step 2 of 2: Click Send", "Then it’s done"), Lines());
        memory.Apply(new Did(T0, 1, DidKind.Done, "Did all 2 steps"), T0);
        Assert.Equal(("Did all 2 steps", ""), Lines());

        (string, string) Lines() => BarTable.Look(Ready, memory.Now) is var look ? (look.Title, look.Small) : default;
    }

    [Fact]
    public void A_stop_button_comes_when_it_takes_long()
    {
        var memory = new BarMemory();
        memory.Apply(new PlanQueued(T0, 1, 1, [new PlanStepInfo(0, StepKind.Command, "Open Mail", "open_app")], false), T0);
        Assert.False(memory.Tick(T0 + TimeSpan.FromSeconds(1)));
        Assert.True(memory.Tick(T0 + BarMemory.Long));
        Assert.True(memory.Now.IsLong);
        memory.Apply(new PlanFinished(T0, 1, PlanOutcome.Succeeded, null), T0 + BarMemory.Long);
        Assert.False(memory.Now.IsLong);
    }

    [Fact]
    public void How_far_a_download_is_is_told_once()
    {
        var memory = new BarMemory();
        AppNote Got(int percent) => new(T0, AppNoteKind.Downloading) { Name = "longer requests", Percent = percent };
        memory.Apply(Got(1), T0);
        memory.Apply(Got(2), T0 + TimeSpan.FromSeconds(1));
        Assert.Equal(2, ((AppNote)memory.Now.News!).Percent);
        memory.Tick(T0 + TimeSpan.FromSeconds(12));
        memory.Apply(Got(3), T0 + TimeSpan.FromSeconds(13));
        Assert.Null(memory.Now.News);
    }

    /// <summary>What an engine said about itself is not true of the next one.</summary>
    [Fact]
    public void Another_start_forgets_everything_but_the_app()
    {
        var memory = new BarMemory();
        memory.Change(f => f with { AppName = "Voice control", TalkKey = "Right Ctrl" });
        foreach (var fact in (BarFact[])[Done, new InFront(T0, "Mail"), new NumbersAre(T0, NumbersShown.Grid), new CameraIs(T0, true, true, true, false), new ListensOnce(T0, true)]) memory.Apply(fact, T0);
        memory.Restart();
        Assert.Equal(new BarFacts { AppName = "Voice control", TalkKey = "Right Ctrl", Lines = memory.Now.Lines, Camera = memory.Now.Camera }, memory.Now);
        // The camera closes a moment after the engine's end, and says so itself.
        Assert.True(memory.Now.Camera!.IsOn);
    }
}
