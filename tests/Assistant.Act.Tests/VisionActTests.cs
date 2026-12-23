using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Vision, Week 2 (17 Dec 2026): which controls get a number on the image, and the click at a point.</summary>
public class VisionActTests
{
    // ---- the marks ------------------------------------------------------------------------------

    private static ScreenSnapshot Snapshot(params ControlInfo[] controls) => new()
    {
        TMs = 1,
        SnapshotId = 5,
        FocusedApp = new FocusedApp("OUTLOOK.EXE", "Outlook", "Inbox"),
        FocusedField = null,
        ListState = ListState.None,
        Controls = controls,
    };

    private static ControlInfo Window() => new("c1", "Inbox", "Window", "", [0, 0, 1600, 900], [ControlPattern.Window], true);

    private static ControlInfo Button(string id, string name, int x, int y, bool enabled = true) =>
        new(id, name, "Button", "", [x, y, 60, 30], [ControlPattern.Invoke], enabled);

    [Fact]
    public void Actionable_controls_with_a_place_get_a_number_but_not_the_window()
    {
        var snapshot = Snapshot(
            Window(),
            Button("c2", "Send", 10, 10),
            Button("c3", "Off", 80, 10, enabled: false),
            new ControlInfo("c4", "Label", "Text", "", [10, 60, 60, 20], [], true),                                         // nothing to do with it
            new ControlInfo("c5", "Recent", "Text", "", [10, 90, 60, 20], [], true) { Source = PerceptionFusion.SourceOcr }, // read off the screen
            new ControlInfo("c6", "Hidden", "Button", "", [0, 0, 0, 0], [ControlPattern.Invoke], true),                      // no place
            Button("c7", "Reply", 150, 10));

        var marks = ImageMarks.Pick(snapshot, max: 80);

        Assert.Equal([2, 5, 7], marks.Select(m => m.Number));
        Assert.Equal([10, 10, 60, 30], marks[0].Rect);
        Assert.Equal([2, 5], ImageMarks.Pick(snapshot, max: 2).Select(m => m.Number));
    }

    [Theory]
    [InlineData("c14", 14)]
    [InlineData("c1", 1)]
    [InlineData("x14", 0)]
    [InlineData("c", 0)]
    [InlineData("c-3", 0)]
    public void A_mark_number_is_the_control_id(string id, int number) => Assert.Equal(number, ImageMarks.Number(id));

    [Fact]
    public void A_mark_is_placed_on_the_scaled_image()
    {
        // The window at [100, 50] shown at half size on a 640 x 480 image.
        Assert.Equal((50, 25, 30, 15), ImageMarks.OnImage([200, 100, 60, 30], [100, 50, 1280, 960], 0.5, 640, 480));
        Assert.Equal((0, 0, 1, 1), ImageMarks.OnImage([100, 50, 1, 1], [100, 50, 1280, 960], 0.5, 640, 480)); // never smaller than a pixel
        Assert.Null(ImageMarks.OnImage([1500, 100, 60, 30], [100, 50, 1280, 960], 0.5, 640, 480));             // right of the image
        Assert.Null(ImageMarks.OnImage([0, 0, 50, 40], [100, 50, 1280, 960], 0.5, 640, 480));                  // above and left of it
    }

    // ---- the click at a point -------------------------------------------------------------------

    private sealed class FakePointer : IPointer
    {
        public nint Under { get; set; } = 1;
        public IReadOnlyList<int> Visible { get; set; } = [0, 0, 1600, 900];
        public List<(int X, int Y)> Clicks { get; } = [];
        public nint WindowAt(int x, int y) => Under;
        public bool Click(int x, int y)
        {
            Clicks.Add((x, y));
            return true;
        }
        public IReadOnlyList<int>? WindowRect(nint window) => Visible;
        public IReadOnlyList<int>? VisibleRect(nint window) => Visible;
    }

    private static (FakePlatform Fake, FakePointer Pointer, TestExecutor Run) Desktop()
    {
        var fake = new FakePlatform();
        var pointer = new FakePointer();
        var platform = fake.Platform with { Pointer = pointer };
        return (fake, pointer, new TestExecutor(HandlerSet.Create(platform), screen: new StaticScreen(fake.Screen)));
    }

    private static Intent Point(int x, int y, int[]? windowRect = null)
    {
        var args = new JsonObject { ["point"] = new JsonArray(x, y), ["name"] = "the blue tick", ["vision"] = "point" };
        if (windowRect is not null) args["window_rect"] = new JsonArray(windowRect.Select(v => (JsonNode)v).ToArray());
        return Intents.Command(IntentAction.ClickNumber, args: args);
    }

    private static Task<ActionResult> Run(TestExecutor run, Intent intent) => run.Executor.Run(intent).WaitAsync(TimeSpan.FromSeconds(5));

    [Fact]
    public async Task A_point_in_the_window_in_front_is_clicked()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;

        var result = await Run(run, Point(1200, 80, [0, 0, 1600, 900]));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal([(1200, 80)], pointer.Clicks);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task A_window_that_moved_since_the_look_is_not_clicked()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;
        pointer.Visible = [200, 0, 1400, 900];

        var result = await Run(run, Point(1200, 80, [0, 0, 1600, 900]));

        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public async Task A_point_outside_the_window_is_not_clicked()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;

        var result = await Run(run, Point(1700, 80));

        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public async Task A_covered_point_is_not_clicked()
    {
        var (fake, pointer, run) = Desktop();
        using var _ = run;
        fake.Windows.Add(7, 300, "Teams", "Call", "TeamsWebView");
        pointer.Under = 7;

        var result = await Run(run, Point(1200, 80));

        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Empty(pointer.Clicks);
    }
}
