using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Resolve;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;
using Seen = Assistant.Act.Platform.Windows.ScreenReading.SeenControl;

namespace Assistant.Act.Tests;

/// <summary>
/// 23 Dec 2026: two "Delete" buttons. Each is on the snapshot with its own number, and the click goes
/// to the one that was seen; when it cannot be told which that is, nothing is clicked.
/// Abhinav's tests (9509e96), those that fit our own way of telling them apart (SameName, 25 Dec 2026).
/// </summary>
public class SameNamedTests
{
    private static readonly IntentTarget SecondDelete = new("c3", "Delete", "Button", "Outlook");

    private static ControlInfo Control(string id, string name, int[] rect, string type = "Button", string automationId = "") =>
        new(id, name, type, automationId, rect, [ControlPattern.Invoke], true);

    /// <summary>Two Delete buttons were seen at y = 100 and y = 200; the second one is meant.</summary>
    private static ActContext Context(FakePlatform fake, int[]? windowThen = null, string automationId = "")
    {
        fake.Screen = fake.Screen with
        {
            Controls = [Control("c1", "Inbox", [0, 0, 1600, 900], "Window"), Control("c2", "Delete", [500, 100, 60, 30], automationId: automationId), Control("c3", "Delete", [500, 200, 60, 30], automationId: automationId)],
        };
        return new ActContext(Intents.Command(IntentAction.Invoke, target: SecondDelete), fake.Screen, TimeProvider.System)
        {
            TargetControl = fake.Screen.Controls[2], TargetWindowRect = windowThen,
        };
    }

    private static Task<IUiElement?> Find(ActPlatform platform, ActContext context) =>
        new ElementResolver(platform).ResolveAsync(context, TargetKind.Control, default);

    [Theory]
    [InlineData("")]
    [InlineData("RowDelete")] // rows of a list often share an automation id
    public async Task The_one_that_was_seen_is_found_not_the_first(string automationId)
    {
        var fake = new FakePlatform();
        fake.AddControl("Delete", automationId: automationId, rect: [500, 100, 60, 30]);
        var second = fake.AddControl("Delete", automationId: automationId, rect: [500, 200, 60, 30]);

        Assert.Same(second, await Find(fake.Platform, Context(fake, automationId: automationId)));
    }

    [Fact]
    public async Task When_the_window_moved_the_place_moves_with_it()
    {
        var fake = new FakePlatform();
        fake.AddControl("Delete", rect: [500, 200, 60, 30]); // the first one, now where the second was
        var second = fake.AddControl("Delete", rect: [500, 300, 60, 30]);
        var platform = fake.Platform with { Pointer = new Moved([0, 100, 1600, 900]) };

        Assert.Same(second, await Find(platform, Context(fake, windowThen: [0, 0, 1600, 900])));
    }

    [Fact]
    public async Task When_it_cannot_be_told_none_is_found()
    {
        var fake = new FakePlatform();
        fake.AddControl("Delete", rect: [500, 150, 60, 30]); // the list moved by half a row: one is as near as the other
        fake.AddControl("Delete", rect: [500, 250, 60, 30]);

        Assert.Null(await Find(fake.Platform, Context(fake)));
    }

    [Fact]
    public async Task A_single_match_is_taken_wherever_it_is_now()
    {
        var fake = new FakePlatform();
        var moved = fake.AddControl("Delete", rect: [40, 700, 60, 30]);
        Assert.Same(moved, await Find(fake.Platform, Context(fake)));
    }

    // ---- What the snapshot lists ---------------------------------------------------------------

    private static Seen Button(string name, int x, int y) =>
        new(name, "Button", "", [x, y, 60, 30], [ControlPattern.Invoke], true, false, Landmarks.Content, null, 0);

    [Fact]
    public void Every_copy_gets_its_own_number_but_one_control_reported_twice_gets_one()
    {
        var window = new Seen("Files", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true, false, Landmarks.Content);
        Seen[] seen = [Button("Delete", 500, 100), Button("Delete", 502, 101), Button("Delete", 500, 140), Button("Delete", 500, 180)];

        var controls = Landmarks.Choose(window, seen, focus: null, max: 20, maxText: 5);

        Assert.Equal([10, 14, 18], controls.Where(c => c.Name == "Delete").Select(c => c.Rect[1] / 10).Order());
        Assert.Equal(controls.Count, controls.Select(c => c.Id).Distinct().Count());
    }

    private sealed class Moved(int[] now) : IPointer
    {
        public nint WindowAt(int x, int y) => 1;
        public bool Click(int x, int y) => true;
        public IReadOnlyList<int>? WindowRect(nint window) => now;
        public IReadOnlyList<int>? VisibleRect(nint window) => now;
    }
}
