using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Screen perception, Week 3 (16 Dec 2026): the mouse grid.</summary>
public class MouseGridTests
{
    // ---- geometry -------------------------------------------------------------------------------

    [Fact]
    public void Nine_cells_left_to_right_top_to_bottom_cover_the_area()
    {
        var cells = MouseGrid.Cells([0, 0, 900, 600]);

        Assert.Equal(Enumerable.Range(1, 9), cells.Select(c => c.Number));
        Assert.Equal([0, 0, 300, 200], cells[0].Rect);
        Assert.Equal([300, 200, 300, 200], cells[4].Rect);
        Assert.Equal([600, 400, 300, 200], cells[8].Rect);
    }

    [Fact]
    public void Odd_sizes_lose_no_pixels()
    {
        var cells = MouseGrid.Cells([10, 20, 100, 50]);
        Assert.Equal(100, cells.Take(3).Sum(c => c.Rect[2]));
        Assert.Equal(50, cells.Where(c => c.Number % 3 == 1).Sum(c => c.Rect[3]));
        Assert.Equal(10, cells[0].Rect[0]);
    }

    [Fact]
    public void Zooming_makes_the_cell_the_new_grid()
    {
        var grid = new MouseGrid();
        grid.Start(7, [0, 0, 900, 900]);

        var cells = grid.Zoom(5)!;

        Assert.Equal([300, 300, 300, 300], grid.Area);
        Assert.Equal(1, grid.Level);
        Assert.Equal([300, 300, 100, 100], cells[0].Rect);
    }

    [Fact]
    public void A_cell_too_small_to_split_is_not_zoomed()
    {
        var grid = new MouseGrid();
        grid.Start(7, [0, 0, 180, 180]);  // cells of 60: a split would give 20 < MinCell
        Assert.False(grid.CanZoom(1));
        Assert.Null(grid.Zoom(1));
        Assert.Equal(0, grid.Level);
    }

    [Fact]
    public void Numbers_outside_1_to_9_are_no_cell()
    {
        var grid = new MouseGrid();
        grid.Start(7, [0, 0, 900, 900]);
        Assert.Null(grid.Cell(0));
        Assert.Null(grid.Cell(10));
        grid.Stop();
        Assert.Null(grid.Cell(5));
        Assert.False(grid.IsActive);
    }

    // ---- handlers -------------------------------------------------------------------------------

    private sealed class FakeOverlay : INumberOverlay
    {
        public List<(int Number, IReadOnlyList<int> Rect)> Shown { get; } = [];
        public bool IsShown { get; private set; }
        public bool GridShown { get; private set; }

        public void Show(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers)
        {
            Shown.Clear();
            Shown.AddRange(numbers);
            IsShown = true;
            GridShown = false;
        }

        public void ShowGrid(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> cells)
        {
            Show(cells);
            GridShown = true;
        }

        public void Hide()
        {
            Shown.Clear();
            IsShown = false;
            GridShown = false;
        }
    }

    private sealed class FakePointer : IPointer
    {
        public nint Under { get; set; } = 1;
        public List<(int X, int Y)> Clicks { get; } = [];
        public nint WindowAt(int x, int y) => Under;
        public bool Click(int x, int y)
        {
            Clicks.Add((x, y));
            return true;
        }
        public IReadOnlyList<int>? WindowRect(nint window) => [0, 0, 900, 900];
    }

    private static (FakePlatform Fake, FakeOverlay Overlay, FakePointer Pointer, MouseGrid Grid, TestExecutor Run) Desktop()
    {
        var fake = new FakePlatform();
        var overlay = new FakeOverlay();
        var pointer = new FakePointer();
        var grid = new MouseGrid();
        var platform = fake.Platform with { Overlay = overlay, Pointer = pointer, Grid = grid };
        return (fake, overlay, pointer, grid, new TestExecutor(HandlerSet.Create(platform), screen: new StaticScreen(fake.Screen)));
    }

    private static Intent ShowGrid() => Intents.Command(IntentAction.ShowNumbers, args: new JsonObject { ["state"] = "on", ["style"] = "grid" });

    private static Intent Cell(int number, bool zoom) =>
        Intents.Command(IntentAction.ClickNumber, args: new JsonObject { ["number"] = number, ["amount"] = number, ["grid"] = true, ["zoom"] = zoom });

    private static Task<ActionResult> Run(TestExecutor run, Intent intent) => run.Executor.Run(intent).WaitAsync(TimeSpan.FromSeconds(5));

    [Fact]
    public async Task Show_grid_draws_nine_cells_over_the_window()
    {
        var (_, overlay, _, grid, run) = Desktop();
        using var _ = run;

        var result = await Run(run, ShowGrid());

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(SayKeys.GridShown, result.Say!.Key);
        Assert.True(overlay.GridShown);
        Assert.Equal(9, overlay.Shown.Count);
        Assert.Equal((nint)1, grid.Window);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task A_bare_number_zooms_and_click_n_clicks_the_centre()
    {
        var (_, overlay, pointer, grid, run) = Desktop();
        using var _ = run;
        await Run(run, ShowGrid());

        var zoomed = await Run(run, Cell(5, zoom: true));
        Assert.Equal(SayKeys.GridZoomed, zoomed.Say!.Key);
        Assert.Equal("zoomed", zoomed.StateAfter);
        Assert.Equal([300, 300, 300, 300], grid.Area);
        Assert.Empty(pointer.Clicks);

        var clicked = await Run(run, Cell(9, zoom: false));
        Assert.Equal(ActionStatus.Done, clicked.Status);
        Assert.Equal(SayKeys.GridClicked, clicked.Say!.Key);
        Assert.Equal([(550, 550)], pointer.Clicks);
        Assert.False(overlay.IsShown);
        Assert.False(grid.IsActive);
        ContractSchema.AssertValid(clicked);
    }

    [Fact]
    public async Task A_number_with_no_grid_is_no_such_number()
    {
        var (_, _, pointer, _, run) = Desktop();
        using var _ = run;

        var result = await Run(run, Cell(5, zoom: false));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(SayKeys.FailedNoSuchNumber, result.Say!.Key);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public async Task A_covered_cell_is_not_clicked()
    {
        var (fake, _, pointer, _, run) = Desktop();
        using var _ = run;
        await Run(run, ShowGrid());
        fake.Windows.Add(7, 300, "Teams", "Call", "TeamsWebView");
        pointer.Under = 7;

        var result = await Run(run, Cell(1, zoom: false));

        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public async Task Hide_grid_ends_it()
    {
        var (_, overlay, _, grid, run) = Desktop();
        using var _ = run;
        await Run(run, ShowGrid());

        await Run(run, Intents.Command(IntentAction.ShowNumbers, args: new JsonObject { ["state"] = "off" }));

        Assert.False(overlay.IsShown);
        Assert.False(grid.IsActive);
    }
}

/// <summary>Fixes from the logs of 16 Dec, 13:03.</summary>
public class LogFixTests
{
    [Fact]
    public async Task Ctrl_t_on_a_new_tab_is_not_a_failed_check()
    {
        // A new tab opened from Chrome's "New Tab" looks the same: same title, same window.
        var fake = new FakePlatform();
        fake.Windows.Add(3, 100, "OUTLOOK", "New Tab - Google Chrome", "Chrome_WidgetWin_1");
        fake.Windows.ForegroundHandle = 3;
        using var run = new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen));

        var result = await run.Executor.Run(Intents.Command(IntentAction.PressKeys,
            args: new JsonObject { ["keys"] = new JsonArray("ctrl", "t") })).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Null(result.Verified);
    }

    [Theory]
    [InlineData("New Tab - Google Chrome", true)]
    [InlineData("New tab - Personal - Microsoft​ Edge", true)]
    [InlineData("Inbox - Outlook", false)]
    public void New_tab_titles(string title, bool looksNew)
    {
        Assert.Equal(looksNew, PressKeysHandler.LooksLikeNewTab(title));
    }
}
