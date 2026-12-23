using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Screen perception, Week 2 (16 Dec 2026): OCR text folded into UI Automation's controls, when to
/// read with OCR, icon-glyph names, and clicking text that has no element.
/// </summary>
public class PerceptionFusionTests
{
    private static readonly int[] WindowRect = [0, 0, 1000, 800];

    private static ControlInfo Window() => new("c1", "Calculator", "Window", "", WindowRect, [ControlPattern.Window], true);

    private static ControlInfo Button(string id, string name, int x, int y, int w = 80, int h = 40) =>
        new(id, name, "Button", name + "Button", [x, y, w, h], [ControlPattern.Invoke], true);

    private static TextWord Word(string text, int x, int y, int w = 50, int h = 16) => new(text, [x, y, w, h], null);

    private static TextLine Line(params TextWord[] words) => new(string.Join(' ', words.Select(w => w.Text)), ScreenRect.Union(words.Select(w => w.Rect))!, words);

    // ---- names --------------------------------------------------------------------------------

    [Theory]
    [InlineData(" Programmer", "Programmer")]  // Calculator's navigation, the Week 1 log's target_gone
    [InlineData(" Graphing", "Graphing")]
    [InlineData("", "")]                         // a glyph alone: an unnamed node
    [InlineData("  Save   as  ", "Save as")]
    [InlineData("Microsoft​ Edge", "Microsoft Edge")]
    [InlineData("Bold", "Bold")]
    public void Names_lose_icon_glyphs_and_extra_space(string raw, string clean)
    {
        Assert.Equal(clean, UiText.Clean(raw));
    }

    // ---- fusion -------------------------------------------------------------------------------

    [Fact]
    public void Text_inside_a_named_control_is_not_added_again()
    {
        var controls = new[] { Window(), Button("c2", "Save", 100, 100) };
        var fused = PerceptionFusion.Fuse(controls, [], [Line(Word("Save", 110, 110))]);

        Assert.Equal(2, fused.Controls.Count);
        Assert.Equal(1, fused.Covered);
        Assert.Equal(0, fused.Added);
    }

    [Fact]
    public void An_unnamed_button_takes_the_text_inside_it_as_its_name()
    {
        var unnamed = new ControlInfo("", "", "Button", "TileOpen", [300, 300, 120, 40], [ControlPattern.Invoke], true);
        var fused = PerceptionFusion.Fuse([Window(), Button("c2", "Save", 100, 100)], [unnamed], [Line(Word("Open", 310, 310), Word("file", 365, 310))]);

        var named = Assert.Single(fused.Controls, c => c.Source == PerceptionFusion.SourceUiaOcr);
        Assert.Equal("Open file", named.Name);
        Assert.Equal("c3", named.Id);
        Assert.Equal("TileOpen", named.AutomationId);
        Assert.Equal([ControlPattern.Invoke], named.Patterns);
        Assert.Equal(1, fused.Named);
        Assert.False(PerceptionFusion.ByPosition(named)); // it has an automation id: UI Automation finds it
    }

    [Fact]
    public void A_big_unnamed_container_is_not_named_from_all_its_text()
    {
        var pane = new ControlInfo("", "", "Pane", "", [0, 0, 900, 700], [ControlPattern.Invoke], true);
        var fused = PerceptionFusion.Fuse([Window()], [pane], [Line(Word("Recent", 50, 50, 70))]);

        Assert.Equal(0, fused.Named);
        var text = Assert.Single(fused.Controls, c => c.Source == PerceptionFusion.SourceOcr);
        Assert.Equal("Recent", text.Name);
    }

    [Fact]
    public void Text_left_over_becomes_text_targets_after_the_ui_automation_ids()
    {
        var controls = new[] { Window(), Button("c2", "Save", 100, 100), Button("c7", "Open", 200, 100) };
        var fused = PerceptionFusion.Fuse(controls, [], [Line(Word("Blank", 400, 400), Word("presentation", 455, 400, 110))]);

        var added = Assert.Single(fused.Controls, c => c.Source == PerceptionFusion.SourceOcr);
        Assert.Equal("Blank presentation", added.Name);
        Assert.Equal("c8", added.Id); // after the highest id: the numbers on screen do not move
        Assert.Equal("Text", added.ControlType);
        Assert.Equal([400, 400, 165, 16], added.Rect);
        Assert.True(PerceptionFusion.ByPosition(added));
        Assert.Equal(["c1", "c2", "c7"], fused.Controls.Take(3).Select(c => c.Id));
    }

    [Fact]
    public void A_line_with_wide_gaps_splits_into_one_target_per_item()
    {
        var line = Line(Word("File", 10, 5, 30), Word("Home", 80, 5, 40), Word("Insert", 160, 5, 50), Word("Design", 212, 5, 50));
        var fused = PerceptionFusion.Fuse([Window()], [], [line]);

        Assert.Equal(["File", "Home", "Insert Design"], fused.Controls.Where(c => c.Source is not null).Select(c => c.Name));
    }

    [Fact]
    public void Text_in_a_document_is_content_and_is_not_added()
    {
        var document = new ControlInfo("c2", "Page 1 content", "Document", "Body", [100, 100, 800, 600], [ControlPattern.Value], true);
        var fused = PerceptionFusion.Fuse([Window(), document], [], [Line(Word("Dear", 150, 150), Word("team", 205, 150))]);

        Assert.Equal(0, fused.Added);
        Assert.Equal(2, fused.Covered);
    }

    [Fact]
    public void A_big_pane_does_not_hide_the_text_inside_it()
    {
        var pane = new ControlInfo("c2", "Ribbon", "Pane", "", [0, 0, 1000, 500], [ControlPattern.Scroll], true);
        var fused = PerceptionFusion.Fuse([Window(), pane], [], [Line(Word("Layout", 100, 100, 60))]);

        Assert.Equal(1, fused.Added);
    }

    [Fact]
    public void A_name_ui_automation_already_has_is_not_added_twice()
    {
        // "Save" elsewhere on screen as plain text would only make "click save" ask "which one?".
        var fused = PerceptionFusion.Fuse([Window(), Button("c2", "Save", 100, 100)], [], [Line(Word("Save", 600, 600)), Line(Word("Help!", 600, 700))]);

        Assert.Equal(["Help!"], fused.Controls.Where(c => c.Source is not null).Select(c => c.Name));
    }

    [Fact]
    public void Single_letters_and_symbols_are_not_targets()
    {
        var fused = PerceptionFusion.Fuse([Window()], [], [Line(Word("x", 10, 10, 8)), Line(Word("=", 10, 60, 8)), Line(Word("—", 10, 90, 8))]);

        Assert.Equal(0, fused.Added);
    }

    [Fact]
    public void Nothing_read_changes_nothing()
    {
        var controls = new[] { Window(), Button("c2", "Save", 100, 100) };
        Assert.Same(controls, PerceptionFusion.Fuse(controls, [], []).Controls);
    }

    [Fact]
    public void At_most_max_added_text_targets()
    {
        var lines = Enumerable.Range(0, 30).Select(i => Line(Word($"Item{i}", 10, i * 20))).ToList();
        var fused = PerceptionFusion.Fuse([Window()], [], lines, maxAdded: 10);

        Assert.Equal(10, fused.Added);
        Assert.Equal("Item0", fused.Controls[1].Name); // reading order: top first
    }

    [Fact]
    public void The_click_point_is_the_centre_of_the_rect()
    {
        Assert.Equal((450, 408), PerceptionFusion.ClickPoint([400, 400, 100, 16]));
    }

    // ---- when to read with OCR ------------------------------------------------------------------

    private static ScreenSnapshot Snapshot(params ControlInfo[] controls) => new()
    {
        TMs = 1,
        SnapshotId = 5,
        FocusedApp = new FocusedApp("POWERPNT.EXE", "PowerPoint", "Presentation1"),
        FocusedField = null,
        ListState = ListState.None,
        Controls = controls,
    };

    [Fact]
    public void A_window_with_few_named_controls_is_read_with_ocr()
    {
        Assert.Equal(OcrTrigger.Sparse, OcrTrigger.Why(Snapshot(Window(), Button("c2", "Save", 1, 1)), unnamedCount: 0));
    }

    [Fact]
    public void A_window_with_enough_named_controls_is_not()
    {
        var many = new[] { Window() }.Concat(Enumerable.Range(2, 10).Select(i => Button($"c{i}", $"B{i}", i, i))).ToArray();
        Assert.Null(OcrTrigger.Why(Snapshot(many), unnamedCount: 0));
        Assert.Equal(OcrTrigger.Unnamed, OcrTrigger.Why(Snapshot(many), unnamedCount: OcrTrigger.UnnamedAtLeast));
        Assert.Equal(OcrTrigger.App, OcrTrigger.Why(Snapshot(many), 0, ["powerpnt.exe"]));
    }

    [Fact]
    public void A_fused_snapshot_is_not_read_again()
    {
        var fused = Snapshot(Window(), new ControlInfo("c2", "Recent", "Text", "", [1, 1, 5, 5], [], true) { Source = PerceptionFusion.SourceOcr });
        Assert.Null(OcrTrigger.Why(fused, unnamedCount: 10));
    }

    [Fact]
    public void The_trigger_thresholds_come_from_config()
    {
        var five = new[] { Window() }.Concat(Enumerable.Range(2, 5).Select(i => Button($"c{i}", $"B{i}", i, i))).ToArray();
        Assert.Equal(OcrTrigger.Sparse, OcrTrigger.Why(Snapshot(five), 0)); // 5 named, default sparse below 8
        Assert.Null(OcrTrigger.Why(Snapshot(five), 0, sparseBelow: 5));
        Assert.Null(OcrTrigger.Why(Snapshot(five), 4, sparseBelow: 5, unnamedAtLeast: 5));
        Assert.Equal(OcrTrigger.Unnamed, OcrTrigger.Why(Snapshot(five), 5, sparseBelow: 5, unnamedAtLeast: 5));
        Assert.Null(OcrTrigger.Why(Snapshot(five), 0, sparseBelow: 0)); // 0: never on sparseness alone
    }

    [Fact]
    public void The_screen_key_is_the_same_for_the_same_screen_and_changes_when_it_moves()
    {
        var a = Snapshot(Window(), Button("c2", "Save", 10, 10));
        var again = a with { SnapshotId = 99, TMs = 12345 };
        Assert.Equal(OcrTrigger.ScreenKey(7, a), OcrTrigger.ScreenKey(7, again));
        Assert.NotEqual(OcrTrigger.ScreenKey(7, a), OcrTrigger.ScreenKey(8, a));                                       // another window
        Assert.NotEqual(OcrTrigger.ScreenKey(7, a), OcrTrigger.ScreenKey(7, Snapshot(Window(), Button("c2", "Save", 30, 10)))); // moved
        Assert.NotEqual(OcrTrigger.ScreenKey(7, a), OcrTrigger.ScreenKey(7, Snapshot(Window(), Button("c2", "Open", 10, 10)))); // renamed
        // Controls OCR added do not change the key: a fused snapshot reuses the read it came from.
        var fused = Snapshot(Window(), Button("c2", "Save", 10, 10),
            new ControlInfo("c3", "Recent", "Text", "", [1, 1, 5, 5], [], true) { Source = PerceptionFusion.SourceOcr });
        Assert.Equal(OcrTrigger.ScreenKey(7, a), OcrTrigger.ScreenKey(7, fused));
    }

    // ---- clicking text by position ----------------------------------------------------------------

    private sealed class FakePointer : IPointer
    {
        public nint Under { get; set; } = 1;
        public IReadOnlyList<int>? Rect { get; set; }
        public List<(int X, int Y)> Clicks { get; } = [];
        public Action? OnClick { get; set; }

        public nint WindowAt(int x, int y) => Under;

        public bool Click(int x, int y)
        {
            Clicks.Add((x, y));
            OnClick?.Invoke();
            return true;
        }

        public IReadOnlyList<int>? WindowRect(nint window) => Rect;
    }

    private static readonly int[] OutlookWindow = [0, 0, 1200, 900];

    private static (FakePlatform Fake, FakePointer Pointer, TestExecutor Run) Desktop(ControlInfo target, Safety.SafetyOptions? safety = null)
    {
        var fake = new FakePlatform();
        fake.Screen = fake.Screen with
        {
            Controls = [new ControlInfo("c1", "Re: Quarterly review - Message", "Window", "", OutlookWindow, [ControlPattern.Window], true), .. fake.Screen.Controls.Skip(1).Select(c => c with { Id = "c" + (Numbering.Number(c.Id) + 10) }), target],
        };
        var pointer = new FakePointer { Rect = OutlookWindow };
        var platform = fake.Platform with { Pointer = pointer };
        return (fake, pointer, new TestExecutor(HandlerSet.Create(platform), safety, screen: new StaticScreen(fake.Screen)));
    }

    private static ControlInfo OcrText(string name = "Blank presentation") =>
        new("c40", name, "Text", "", [400, 400, 100, 16], [], true) { Source = PerceptionFusion.SourceOcr };

    private static Intent Click(ControlInfo target, IntentAction action = IntentAction.Invoke) =>
        Intents.Command(action, target: new IntentTarget(target.Id, target.Name, target.ControlType, "Outlook"),
            args: action == IntentAction.ClickNumber ? new JsonObject { ["number"] = 40 } : null);

    [Theory]
    [InlineData(IntentAction.Invoke)]
    [InlineData(IntentAction.ClickNumber)]
    public async Task Ocr_text_is_clicked_at_its_centre(IntentAction action)
    {
        var target = OcrText();
        var (_, pointer, run) = Desktop(target);
        using var _ = run;

        var result = await run.Executor.Run(Click(target, action)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(ExecMethod.Mouse, result.Method);
        Assert.Equal([(450, 408)], pointer.Clicks);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task A_click_that_opens_a_window_is_verified()
    {
        var target = OcrText();
        var (fake, pointer, run) = Desktop(target);
        using var _ = run;
        pointer.OnClick = () => fake.Windows.Add(5, 100, "OUTLOOK", "Insert File", "#32770");

        var result = await run.Executor.Run(Click(target)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.True(result.Verified);
    }

    [Fact]
    public async Task Ocr_text_is_not_clicked_after_the_window_moved()
    {
        var target = OcrText();
        var (_, pointer, run) = Desktop(target);
        using var _ = run;
        pointer.Rect = [200, 0, 1200, 900];

        var result = await run.Executor.Run(Click(target)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public async Task Ocr_text_is_not_clicked_when_another_window_covers_it()
    {
        var target = OcrText();
        var (fake, pointer, run) = Desktop(target);
        using var _ = run;
        fake.Windows.Add(7, 300, "Teams", "Meeting", "TeamsWebView");
        pointer.Under = 7;

        var result = await run.Executor.Run(Click(target)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public async Task A_text_label_ui_automation_cannot_find_is_clicked_where_it_was_seen()
    {
        // A label merged from two text nodes has a name no single element has (Calculator, 16 Dec).
        var label = new ControlInfo("c40", "Turn on night light", "Text", "", [400, 400, 100, 16], [], true);
        var (_, pointer, run) = Desktop(label);
        using var _ = run;

        var result = await run.Executor.Run(Click(label)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal([(450, 408)], pointer.Clicks);
    }

    [Fact]
    public async Task A_button_ui_automation_cannot_find_is_still_target_gone()
    {
        var button = new ControlInfo("c40", "Gone", "Button", "GoneButton", [400, 400, 100, 16], [ControlPattern.Invoke], true);
        var (_, pointer, run) = Desktop(button);
        using var _ = run;

        var result = await run.Executor.Run(Click(button)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public async Task Risky_ocr_text_still_asks_first()
    {
        var target = OcrText("Delete account");
        var (_, pointer, run) = Desktop(target, new Safety.SafetyOptions { RiskWords = ["delete"] });
        using var _ = run;

        var result = await run.Executor.Run(Click(target)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.NeedsConfirm, result.Status);
        Assert.Empty(pointer.Clicks);
    }
}
