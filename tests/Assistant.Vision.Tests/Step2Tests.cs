using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 2: point and speak with the mouse. Synthetic word times and pointer tracks, no Windows.</summary>
public class Step2Tests
{
    private static readonly DeixisGrammar Grammar = DeixisGrammar.Load();
    private static readonly DeixisConfig Deixis = GestureConfig.Default.Deixis;

    private static readonly ControlRef Bold = new("Bold", "Button", [100, 50, 30, 30], [ControlPattern.Toggle], true);
    private static readonly ControlRef Italic = new("Italic", "Button", [132, 50, 30, 30], [ControlPattern.Toggle], true);
    private static readonly ControlRef Send = new("Send", "Button", [400, 50, 60, 30], [ControlPattern.Invoke], true);
    private static readonly ControlRef File = new("File", "MenuItem", [10, 10, 40, 20], [ControlPattern.ExpandCollapse], true);
    private static readonly ControlRef Report = new("Report.docx", "ListItem", [200, 300, 300, 22], [ControlPattern.Invoke, ControlPattern.SelectionItem], true);
    private static readonly ControlRef TabA = new("Notes.txt", "TabItem", [300, 0, 120, 32], [ControlPattern.SelectionItem], true);
    private static readonly ControlRef Toolbar = new("Formatting", "ToolBar", [0, 40, 800, 50], [], true);

    /// <summary>"click this" heard at utterance start 10 000 ms: "click" 10 000-10 250, "this" 10 300-10 550.</summary>
    private static SpeechResult Said(string text, double confidence = 0.95, int startMs = 10_000)
    {
        var words = new List<WordInfo>();
        var at = 0;
        foreach (var word in text.Split(' '))
        {
            words.Add(new WordInfo(word, at, at + 250, confidence));
            at += 300;
        }
        var audio = at;
        return new SpeechResult
        {
            TMs = startMs + audio + 400, UtteranceId = 7, Text = text, Confidence = confidence, Words = words,
            Activation = Activation.PushToTalk, EndReason = EndReason.KeyReleased, Profile = Profile.Default,
            AudioMs = audio, LatencyMs = 400, Model = "test",
        };
    }

    /// <summary>Samples every ~16.7 ms from <paramref name="fromMs"/> to <paramref name="toMs"/>, on what <paramref name="at"/> says at each time.</summary>
    private static PointerHistory Track(long fromMs, long toMs, Func<long, (int X, int Y, ControlRef? On)> at, PointerSource source = PointerSource.Mouse)
    {
        var history = new PointerHistory(10, 60);
        for (var t = (double)fromMs; t <= toMs; t += 1000.0 / 60)
        {
            var (x, y, on) = at((long)t);
            history.Add(new PointerSample((long)t, x, y, source, on));
        }
        return history;
    }

    private static DeixisOutcome Resolve(DeicticRequest request, PointerHistory history, int word = 0, Func<ControlRef, bool>? visible = null)
    {
        var w = request.Words[word];
        var (from, to) = DeixisResolver.Window(w, Deixis);
        return DeixisResolver.Resolve(w, history.Between(from, to), Deixis, visible);
    }

    private static ScreenSnapshot Snapshot(params ControlRef[] controls) => new()
    {
        TMs = 9_000, SnapshotId = 42, FocusedApp = new FocusedApp("WINWORD.EXE", "Word", "Doc1 - Word"), FocusedField = null,
        ListState = ListState.None,
        Controls = [new ControlInfo("c1", "Doc1 - Word", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true),
            .. controls.Select((c, i) => new ControlInfo($"c{i + 2}", c.Name, c.ControlType, "", c.Rect, c.Patterns, c.Enabled))],
    };

    private static DeixisPlan Plan(string text, PointerHistory history, ScreenSnapshot? snapshot = null, double confidence = 0.95,
        Func<int, int, WindowUnder?>? windowAt = null)
    {
        var speech = Said(text, confidence);
        var request = Grammar.Match(speech) ?? throw new InvalidOperationException($"\"{text}\" is not a pointing phrase");
        var outcomes = request.Words.Select((_, i) => Resolve(request, history, i)).ToList();
        var id = 100;
        return DeixisPlanner.Plan(request, outcomes, speech, snapshot ?? Snapshot(Bold, Italic, Send, File, Report, TabA, Toolbar),
            () => id++, 11_000, Deixis.MinShare, windowAt);
    }

    // ---- The grammar ----------------------------------------------------------------------------

    [Theory]
    [InlineData("Click this.", DeixisVerb.Click)]
    [InlineData("click that", DeixisVerb.Click)]
    [InlineData("Click it", DeixisVerb.Click)]
    [InlineData("Double-click this.", DeixisVerb.DoubleClick)]
    [InlineData("double click it", DeixisVerb.DoubleClick)]
    [InlineData("Right-click that.", DeixisVerb.RightClick)]
    [InlineData("Open this.", DeixisVerb.Open)]
    [InlineData("Select this.", DeixisVerb.Select)]
    [InlineData("What is this?", DeixisVerb.WhatIs)]
    [InlineData("What's that?", DeixisVerb.WhatIs)]
    [InlineData("Close that.", DeixisVerb.Close)]
    [InlineData("Click here.", DeixisVerb.ClickHere)]
    [InlineData("click there", DeixisVerb.ClickHere)]
    [InlineData("Scroll here.", DeixisVerb.ScrollDownHere)]
    [InlineData("scroll down there", DeixisVerb.ScrollDownHere)]
    [InlineData("Scroll up here.", DeixisVerb.ScrollUpHere)]
    [InlineData("Drag this here.", DeixisVerb.Drag)]
    [InlineData("drag that over to there", DeixisVerb.Drag)]
    [InlineData("Please click this.", DeixisVerb.Click)]
    [InlineData("click this please", DeixisVerb.Click)]
    public void Pointing_phrases_said_alone_are_heard(string text, DeixisVerb verb) => Assert.Equal(verb, Grammar.Match(Said(text))?.Verb);

    [Theory]
    [InlineData("click this button")]
    [InlineData("click Bold")]
    [InlineData("select that")]        // Part 2's select_that: the last dictation
    [InlineData("select it")]
    [InlineData("close this")]         // Part 2's close_window: the window in front
    [InlineData("close it")]
    [InlineData("I want to click this")]
    [InlineData("drag this")]
    [InlineData("scroll down")]
    public void Anything_else_is_left_to_Part_2(string text) => Assert.Null(Grammar.Match(Said(text)));

    [Fact]
    public void The_pointing_word_carries_its_time_on_the_app_clock()
    {
        var request = Grammar.Match(Said("click this"))!;
        var word = Assert.Single(request.Words);
        Assert.Equal(DeixisSlot.This, word.Slot);
        Assert.Equal("this", word.Word);
        Assert.Equal(10_300, word.StartMs); // utterance start (t_ms - latency - audio) + the word's own offset
        Assert.Equal(10_550, word.EndMs);
        Assert.Equal((9_900L, 10_550L), DeixisResolver.Window(word, Deixis)); // 400 ms before the word to its end
    }

    [Fact]
    public void A_hyphenated_word_gives_two_tokens_with_one_time()
    {
        var request = Grammar.Match(Said("Double-click this."))!;
        Assert.Equal("double click this", request.Normalized);
        Assert.Equal(10_300, request.Words[0].StartMs); // "this" is the second recognised word
    }

    [Fact]
    public void Drag_has_its_two_pointing_words_in_order()
    {
        var request = Grammar.Match(Said("drag this to here"))!;
        Assert.Equal([DeixisSlot.This, DeixisSlot.Here], request.Words.Select(w => w.Slot));
        Assert.True(request.Words[1].StartMs > request.Words[0].EndMs);
    }

    [Fact]
    public void Pointing_phrases_take_from_Part_2_only_the_click_and_close_phrases_meant_for_the_pointer()
    {
        // "click that" / "click here" were Part 2's click_short (v2 click_pointer: nothing ran); "close that" closed the
        // window in front, and now closes what the pointer is on. Nothing else Part 2 knows is taken.
        // A <this> slot (this, that, it: deictic_words) is filled with each of its words; other slots can't be a pointing phrase.
        var data = UnderstandData.Load();
        var grammar = data.Commands.Commands.SelectMany(c => c.Patterns)
            .SelectMany(p => p.Text.Contains("<this>") ? data.Config.DeicticWords.Select(w => p.Text.Replace("<this>", w)) : [p.Text])
            .Select(VisionPhrases.Normalize).ToHashSet();
        var taken = Grammar.Phrases().Where(grammar.Contains).Order().ToList();
        Assert.Equal(["click here", "click that", "close that"], taken);
    }

    [Fact]
    public void A_grammar_without_every_verb_or_with_a_pointless_phrase_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => DeixisGrammar.Parse("deixis:\n  this_words: [this]\n  here_words: [here]\n  phrases:\n    click: [\"click <this>\"]\n"));
        Assert.Throws<InvalidDataException>(() => DeixisGrammar.Parse("deixis:\n  this_words: [this]\n  here_words: [this]\n  phrases: {}\n"));
    }

    // ---- The pointer history --------------------------------------------------------------------

    [Fact]
    public void History_keeps_ten_seconds_and_answers_a_window()
    {
        var history = Track(0, 20_000, t => ((int)(t / 100), 0, null));
        Assert.All(history.Between(0, 30_000), s => Assert.True(s.TMs >= 10_000 - 20));
        var window = history.Between(15_000, 15_100);
        Assert.InRange(window.Count, 6, 7);
        Assert.Equal(PointerSource.Mouse, history.LastMoved);
    }

    // ---- Resolving "this" (the brief's four cases) ----------------------------------------------

    [Fact]
    public void Pointer_still_on_a_button_is_that_button()
    {
        var history = Track(9_000, 11_000, _ => (115, 65, Bold));
        var outcome = Resolve(Grammar.Match(Said("click this"))!, history);
        Assert.Equal(DeixisChoice.Control, outcome.Choice);
        Assert.Same(Bold, outcome.Control);
        Assert.Equal(1.0, outcome.Candidates[0].Share);
        Assert.Equal("majority", outcome.Why);
        Assert.InRange(outcome.Samples, 38, 41); // 650 ms at 60 Hz
    }

    [Fact]
    public void Pointer_crossing_two_buttons_asks_which()
    {
        // Bold for the first half of the window (9 900-10 225), Italic for the rest.
        var history = Track(9_000, 11_000, t => t < 10_225 ? (115, 65, Bold) : (147, 65, Italic));
        var outcome = Resolve(Grammar.Match(Said("click this"))!, history);
        Assert.Equal(DeixisChoice.Ask, outcome.Choice);
        Assert.Equal(["Bold", "Italic"], outcome.Candidates.Select(c => c.Control.Name).Order());
        Assert.All(outcome.Candidates, c => Assert.InRange(c.Share, 0.4, 0.6));

        var plan = Plan("click this", history);
        var ask = Assert.Single(plan.Intents);
        Assert.Equal(IntentKind.Clarify, ask.Kind);
        Assert.Equal(IntentAction.AskUser, ask.Action);
        Assert.Matches("^The (Bold|Italic) button or the (Bold|Italic) button\\?$", ask.Args["question"]!.GetValue<string>());
        Assert.Equal(2, ((JsonArray)ask.Args["options"]!).Count);
        Assert.All((JsonArray)ask.Args["options"]!, o => Assert.StartsWith("c", o!["control_id"]!.GetValue<string>()));
    }

    [Fact]
    public void Mostly_on_one_button_is_that_button()
    {
        // Italic only for the window's first 150 ms, then Bold: Bold has more than 60%.
        var history = Track(9_000, 11_000, t => t < 10_050 ? (147, 65, Italic) : (115, 65, Bold));
        var outcome = Resolve(Grammar.Match(Said("click this"))!, history);
        Assert.Equal(DeixisChoice.Control, outcome.Choice);
        Assert.Same(Bold, outcome.Control);
        Assert.InRange(outcome.Candidates[0].Share, 0.75, 0.8);
    }

    [Fact]
    public void A_word_said_before_the_pointer_arrives_is_not_about_where_it_arrives()
    {
        // Over empty space until 10 900, then on Send: the word ended at 10 550.
        var history = Track(9_000, 12_000, t => t < 10_900 ? (600, 600, null) : (420, 65, Send));
        var plan = Plan("click this", history);
        Assert.Equal(DeixisChoice.None, plan.Outcomes[0].Outcome.Choice);
        Assert.Equal("nothing_named", plan.Outcomes[0].Outcome.Why);
        Assert.Empty(plan.Intents);
        Assert.Equal("Nothing to click here. Say “click here” to click this spot.", plan.Say);
        Assert.True(plan.NothingToClick);
        Assert.Equal((600, 600), plan.At);
        Assert.False(Plan("what is this", history).NothingToClick);
    }

    /// <summary>A page has just opened, and what the camera knows is still the old one.</summary>
    [Fact]
    public void Before_it_says_that_nothing_is_there_it_looks_once_more()
    {
        var history = Track(9_000, 11_000, _ => (420, 65, null));
        var word = Grammar.Match(Said("click this"))!.Words[0];
        var (from, to) = DeixisResolver.Window(word, Deixis);
        var samples = history.Between(from, to);
        var reads = 0;
        Func<int, int, ControlRef?> Again(ControlRef? there)
        {
            reads++;
            return (x, y) => (x, y) == (420, 65) ? there : null;
        }
        Assert.Equal(DeixisChoice.None, DeixisResolver.Resolve(word, samples, Deixis).Choice);
        var found = DeixisResolver.Resolve(word, samples, Deixis, readAgain: () => Again(Send));
        Assert.Equal((DeixisChoice.Control, Send), (found.Choice, found.Control));
        Assert.Equal("nothing_named", DeixisResolver.Resolve(word, samples, Deixis, readAgain: () => Again(null)).Why);
        // Covered by another window is as good as not there.
        Assert.Equal(DeixisChoice.None, DeixisResolver.Resolve(word, samples, Deixis, _ => false, () => Again(Send)).Choice);
        Assert.Equal(3, reads);
        // Something was there: nothing is read again.
        Assert.Equal(DeixisChoice.Control, DeixisResolver.Resolve(word, [.. samples.Select(s => s with { Control = Send })], Deixis, readAgain: () => Again(null)).Choice);
        Assert.Equal(3, reads);
    }

    [Fact]
    public void No_control_under_the_pointer_clicks_nothing()
    {
        var history = Track(9_000, 11_000, _ => (700, 500, null));
        var plan = Plan("click this", history);
        Assert.Empty(plan.Intents);
        Assert.Equal(DeixisPlanner.NothingNamed, plan.Say);
        Assert.Equal(DeixisChoice.None, plan.Outcomes[0].Outcome.Choice);
    }

    [Fact]
    public void No_samples_at_all_says_so()
    {
        var outcome = Resolve(Grammar.Match(Said("click this"))!, new PointerHistory(10, 60));
        Assert.Equal(DeixisChoice.None, outcome.Choice);
        Assert.Equal("no_samples", outcome.Why);
    }

    [Fact]
    public void A_container_is_not_a_target_and_a_button_on_it_wins_over_it()
    {
        Assert.False(Toolbar.Targetable);
        Assert.Same(Bold, LiveControlsAt([Toolbar, Bold], 115, 65));
        Assert.Null(LiveControlsAt([Toolbar], 500, 65));
    }

    private static ControlRef? LiveControlsAt(IReadOnlyList<ControlRef> controls, int x, int y) =>
        controls.Where(c => c.Targetable && c.Contains(x, y)).OrderBy(c => c.Area).FirstOrDefault();

    [Fact]
    public void A_covered_control_is_left_out()
    {
        var history = Track(9_000, 11_000, _ => (115, 65, Bold));
        var outcome = Resolve(Grammar.Match(Said("click this"))!, history, visible: c => c.Name != "Bold");
        Assert.Equal(DeixisChoice.None, outcome.Choice);
    }

    // ---- What it becomes ------------------------------------------------------------------------

    [Fact]
    public void Click_this_on_a_toggle_button_is_a_toggle_of_the_snapshots_control()
    {
        var plan = Plan("click this", Track(9_000, 11_000, _ => (115, 65, Bold)), confidence: 0.9);
        var intent = Assert.Single(plan.Intents);
        Assert.Equal(IntentAction.Toggle, intent.Action);
        Assert.Equal(IntentSource.SpeechPointer, intent.Source);
        Assert.Equal(IntentKind.Command, intent.Kind);
        Assert.Equal("c2", intent.Target!.ControlId);
        Assert.Equal("Word", intent.Target.App);
        Assert.Equal(42, intent.SnapshotId);
        Assert.Equal(0.9, intent.Confidence); // min(speech 0.9, share 1.0)
        Assert.True(intent.Args["exact_phrase"]!.GetValue<bool>());
        Assert.Equal("click", intent.Args["deixis"]!.GetValue<string>());
        Schema.AssertValid(intent);
        Schema.AssertValid(plan.Decision);
    }

    [Fact]
    public void Confidence_is_the_lower_of_speech_and_share()
    {
        var plan = Plan("click this", Track(9_000, 11_000, t => t < 10_100 ? (147, 65, Italic) : (420, 65, Send)), confidence: 0.97);
        var intent = Assert.Single(plan.Intents);
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("Send", intent.Target!.Name);
        Assert.InRange(intent.Confidence, 0.6, 0.7);
    }

    [Fact]
    public void A_control_not_in_the_snapshot_is_clicked_where_it_was_seen()
    {
        var plan = Plan("click this", Track(9_000, 11_000, _ => (420, 65, Send)), Snapshot(Bold));
        var intent = Assert.Single(plan.Intents);
        Assert.Equal(IntentAction.ClickPoint, intent.Action);
        Assert.Null(intent.Target!.ControlId);
        Assert.Equal("Send", intent.Target.Name);
        Assert.Equal(430, intent.Args["x"]!.GetValue<int>());
        Assert.Equal(65, intent.Args["y"]!.GetValue<int>());
        Schema.AssertValid(intent);
    }

    [Theory]
    [InlineData("click this", IntentAction.ClickPoint, "left", 1)]       // a click on a file selects it (Invoke would open it)
    [InlineData("select this", IntentAction.ClickPoint, "left", 1)]
    [InlineData("open this", IntentAction.ClickPoint, "left", 2)]        // a file opens with a double click
    [InlineData("double click this", IntentAction.ClickPoint, "left", 2)]
    [InlineData("right click this", IntentAction.ClickPoint, "right", 1)]
    public void On_a_file(string text, IntentAction action, string button, int clicks)
    {
        var plan = Plan(text, Track(9_000, 11_000, _ => (250, 310, Report)));
        var intent = Assert.Single(plan.Intents);
        Assert.Equal(action, intent.Action);
        Assert.Equal(button, intent.Args["button"]!.GetValue<string>());
        Assert.Equal(clicks, intent.Args["clicks"]!.GetValue<int>());
        Assert.Equal("Report.docx", intent.Target!.Name);
        Schema.AssertValid(intent);
    }

    [Fact]
    public void Open_this_on_a_menu_is_a_click()
    {
        var intent = Assert.Single(Plan("open this", Track(9_000, 11_000, _ => (20, 15, File))).Intents);
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("File", intent.Target!.Name);
    }

    [Fact]
    public void What_is_this_describes_without_acting()
    {
        var intent = Assert.Single(Plan("what is this", Track(9_000, 11_000, _ => (115, 65, Bold))).Intents);
        Assert.Equal(IntentAction.Describe, intent.Action);
        Assert.Equal("button", intent.Args["kind"]!.GetValue<string>());
        Schema.AssertValid(intent);
    }

    [Fact]
    public void Click_here_clicks_the_median_spot_and_names_the_control_there()
    {
        var plan = Plan("click here", Track(9_000, 11_000, t => (420 + (int)(t % 3), 65, Send)));
        var intent = Assert.Single(plan.Intents);
        Assert.Equal(IntentAction.ClickPoint, intent.Action);
        Assert.Equal(421, intent.Args["x"]!.GetValue<int>());
        Assert.Equal("Send", intent.Target!.Name); // so Block 9 still asks before a Send
        Assert.Equal(DeixisChoice.Point, plan.Outcomes[0].Outcome.Choice);
    }

    [Fact]
    public void Click_here_on_nothing_named_clicks_the_spot()
    {
        var intent = Assert.Single(Plan("click here", Track(9_000, 11_000, _ => (700, 500, null))).Intents);
        Assert.Equal(IntentAction.ClickPoint, intent.Action);
        Assert.Null(intent.Target);
        Assert.Equal(0.95, intent.Confidence);
        Schema.AssertValid(intent);
    }

    [Theory]
    [InlineData("scroll here", "down")]
    [InlineData("scroll up here", "up")]
    public void Scroll_here_turns_the_wheel_at_the_spot(string text, string direction)
    {
        var intent = Assert.Single(Plan(text, Track(9_000, 11_000, _ => (700, 500, null))).Intents);
        Assert.Equal(IntentAction.ScrollPoint, intent.Action);
        Assert.Equal(direction, intent.Args["direction"]!.GetValue<string>());
        Assert.Equal(DeixisPlanner.ScrollNotches, intent.Args["amount"]!.GetValue<int>());
        Schema.AssertValid(intent);
    }

    [Fact]
    public void Drag_this_here_is_down_move_up()
    {
        // On the file while "this" is said, then over the empty space while "here" is said.
        var plan = Plan("drag this to here", Track(9_000, 12_000, t => t < 10_600 ? (250, 310, Report) : (800, 600, null)));
        Assert.Equal([IntentAction.PointerDown, IntentAction.PointerMove, IntentAction.PointerUp], plan.Intents.Select(i => i.Action));
        Assert.Equal(350, plan.Intents[0].Args["x"]!.GetValue<int>()); // the file's centre
        Assert.Equal("Report.docx", plan.Intents[0].Target!.Name);
        Assert.Equal(800, plan.Intents[2].Args["x"]!.GetValue<int>());
        Assert.Equal(2, plan.Outcomes.Count);
        Assert.Equal([100, 101, 102], plan.Intents.Select(i => i.IntentId));
        Assert.All(plan.Intents, Schema.AssertValid);
    }

    [Fact]
    public void Close_that_on_a_tab_closes_the_tab()
    {
        var intent = Assert.Single(Plan("close that", Track(9_000, 11_000, _ => (360, 16, TabA))).Intents);
        Assert.Equal(IntentAction.CloseWindow, intent.Action);
        Assert.Equal("tab", intent.Args["scope"]!.GetValue<string>());
        Assert.Equal("Notes.txt", intent.Target!.Name);
        Schema.AssertValid(intent);
    }

    [Fact]
    public void Close_that_elsewhere_closes_the_window_under_the_pointer()
    {
        var plan = Plan("close that", Track(9_000, 11_000, _ => (700, 500, null)), windowAt: (_, _) => new WindowUnder("Untitled - Notepad", "Notepad", false));
        var intent = Assert.Single(plan.Intents);
        Assert.Equal(IntentAction.CloseWindow, intent.Action);
        Assert.Equal("window", intent.Args["scope"]!.GetValue<string>());
        Assert.Equal("Untitled - Notepad", intent.Target!.Name);
        Assert.Equal([700, 500], ((JsonArray)intent.Args["point"]!).Select(n => n!.GetValue<int>()));
        Assert.Equal("No window there to close.", Plan("close that", Track(9_000, 11_000, _ => (700, 500, null))).Say);
    }

    [Fact]
    public void The_deixis_log_line_is_valid_and_names_the_choice()
    {
        var plan = Plan("click this", Track(9_000, 11_000, _ => (115, 65, Bold)));
        var (word, outcome) = plan.Outcomes[0];
        var line = DeixisPlanner.LogLine("20261218-101500-ab12", 7, word, outcome, 11_000, 100);
        Schema.AssertValid(line);
        Assert.Equal("Bold", line.ChoiceName);
        Assert.Equal(DeixisChoice.Control, line.Choice);
        Assert.Equal(PointerSource.Mouse, line.PointerSource);
        Assert.Contains("the Bold button", DeixisPlanner.Line(word, outcome));
    }

    [Fact]
    public void Snapshot_matching_allows_a_few_pixels_and_then_overlap()
    {
        var snapshot = Snapshot(Bold with { Rect = [102, 51, 30, 30] });
        Assert.Equal("c2", DeixisPlanner.InSnapshot(snapshot, Bold)!.Id);
        Assert.Equal("c2", DeixisPlanner.InSnapshot(Snapshot(Bold with { Rect = [108, 50, 30, 30] }), Bold)!.Id);
        Assert.Null(DeixisPlanner.InSnapshot(Snapshot(Bold with { Rect = [300, 300, 30, 30] }), Bold));
        Assert.Null(DeixisPlanner.InSnapshot(Snapshot(Italic), Bold));
    }
}
