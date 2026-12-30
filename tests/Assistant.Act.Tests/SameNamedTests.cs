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
    public async Task With_same_named_off_the_first_is_taken_as_before()
    {
        var fake = new FakePlatform();
        var first = fake.AddControl("Delete", rect: [500, 100, 60, 30]);
        fake.AddControl("Delete", rect: [500, 200, 60, 30]);

        Assert.Same(first, await Find(fake.Platform with { SameNamed = false }, Context(fake)));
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
    public async Task When_it_cannot_be_told_none_is_found_and_the_note_says_why()
    {
        var fake = new FakePlatform();
        fake.AddControl("Delete", rect: [500, 150, 60, 30]); // the list moved by half a row: one is as near as the other
        fake.AddControl("Delete", rect: [500, 250, 60, 30]);
        var context = Context(fake);

        Assert.Null(await Find(fake.Platform, context));
        Assert.Contains(context.Notes, n => n.Contains("2 controls match", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_single_match_is_taken_wherever_it_is_now()
    {
        var fake = new FakePlatform();
        var moved = fake.AddControl("Delete", rect: [40, 700, 60, 30]);
        Assert.Same(moved, await Find(fake.Platform, Context(fake)));
    }

    [Fact]
    public void Of_two_fields_with_one_name_the_target_is_found_by_place_not_by_the_keyboard()
    {
        var fake = new FakePlatform();
        fake.Screen = fake.Screen with
        {
            FocusedField = new FocusedField("Amount", "Edit", FieldKind.PlainText, IsPassword: false),
            Controls = [Control("c1", "Form", [0, 0, 900, 900], "Window"), Control("c2", "Amount", [10, 10, 90, 20], "Edit"), Control("c3", "Amount", [10, 50, 90, 20], "Edit")],
        };
        var intent = Intents.Command(IntentAction.Focus, target: new IntentTarget("c3", "Amount", "Edit", "Outlook"));
        Assert.Equal(TargetKind.Control, ActionTargets.Classify(fake.Context(intent)));

        fake.Screen = fake.Screen with { Controls = [.. fake.Screen.Controls.Take(2)] };
        Assert.Equal(TargetKind.FocusedField, ActionTargets.Classify(fake.Context(intent)));
    }

    // ---- The nearest one -----------------------------------------------------------------------

    private static FoundElement At(string name, int y) => new(new FakeUiElement { Name = name }, name, [500, y, 60, 30]);

    [Theory]
    [InlineData(200, 260, 0)]   // still there
    [InlineData(208, 214, 0)]   // within 12 pixels
    [InlineData(230, 290, 0)]   // moved 30, the other is 90 away
    [InlineData(240, 270, null)] // moved 40, the other only 70 away: not clear
    public void The_nearest_wins_only_when_it_is_clearly_nearest(int first, int second, int? expected)
    {
        FoundElement[] found = [At("Delete", first), At("Delete", second)];
        Assert.Equal(expected is { } i ? found[i] : null, SameNamed.Nearest(found, "Delete", [500, 200, 60, 30]));
    }

    [Fact]
    public void An_exact_name_comes_before_a_nearer_place()
    {
        FoundElement[] found = [At("Archive", 200), At("Delete", 600)]; // both rows' buttons have the id "RowButton"
        Assert.Same(found[1], SameNamed.Nearest(found, "delete", [500, 200, 60, 30]));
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

    private static Seen Kind(string name, string controlType, int[] rect, params ControlPattern[] patterns) =>
        new(name, controlType, "", rect, patterns, true, false, Landmarks.Menu, null, 0);

    [Fact]
    public void One_control_listed_as_two_types_gets_one_number()
    {
        // The new Notepad's menu bar, 28 Dec 2026.
        var window = new Seen("Notepad", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true, false, Landmarks.Content);
        Seen[] seen =
        [
            Kind("File", "MenuItem", [59, 146, 41, 32], ControlPattern.Invoke, ControlPattern.ExpandCollapse), Kind("File", "Button", [59, 146, 41, 32], ControlPattern.Invoke),
            Kind("Edit", "Button", [108, 146, 44, 32], ControlPattern.Invoke), Kind("Edit", "MenuItem", [108, 146, 44, 32], ControlPattern.Invoke, ControlPattern.ExpandCollapse),
            Kind("Font", "ComboBox", [300, 146, 120, 32], ControlPattern.ExpandCollapse, ControlPattern.Value), Kind("Font", "Edit", [302, 148, 96, 28], ControlPattern.Value),
        ];

        var controls = Landmarks.Choose(window, seen, focus: null, max: 20, maxText: 5);

        Assert.Equal(["ComboBox Font", "MenuItem Edit", "MenuItem File"], controls.Skip(1).Select(c => $"{c.ControlType} {c.Name}").Order());
        Assert.Equal(["c1", "c2", "c3", "c4"], controls.Select(c => c.Id));
    }

    [Fact]
    public void A_box_and_a_button_of_one_name_stay_two_and_so_do_two_places()
    {
        var window = new Seen("Page", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true, false, Landmarks.Content);
        Seen[] seen =
        [
            Kind("Search", "Edit", [100, 10, 300, 30], ControlPattern.Value), Kind("Search", "Button", [100, 10, 300, 30], ControlPattern.Invoke),
            Kind("Settings", "Button", [100, 100, 60, 30], ControlPattern.Invoke), Kind("Settings", "Hyperlink", [100, 140, 60, 30], ControlPattern.Invoke),
        ];

        var controls = Landmarks.Choose(window, seen, focus: null, max: 20, maxText: 5);

        Assert.Equal(2, controls.Count(c => c.Name == "Search"));
        Assert.Equal(2, controls.Count(c => c.Name == "Settings"));
    }

    [Fact]
    public void The_words_inside_a_link_are_not_a_second_control_but_a_label_elsewhere_is()
    {
        static Seen Label(string name, int x, int y) => new(name, "Text", "", [x, y, 50, 20], [], true, false, Landmarks.Content);
        var window = new Seen("Shop", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true, false, Landmarks.Content);
        Seen[] seen = [Button("Pricing", 100, 100) with { ControlType = "Hyperlink" }, Label("Pricing", 105, 105), Button("Search", 100, 300), Label("Search", 100, 500)];

        var controls = Landmarks.Choose(window, seen, focus: null, max: 20, maxText: 5);

        Assert.Equal("Hyperlink", Assert.Single(controls, c => c.Name == "Pricing").ControlType);
        Assert.Equal(["Button", "Text"], controls.Where(c => c.Name == "Search").Select(c => c.ControlType));
        Assert.Equal(Enumerable.Range(1, controls.Count).Select(i => $"c{i}"), controls.Select(c => c.Id));
    }

    [Fact]
    public void On_the_picture_copies_only_get_the_marks_left_over()
    {
        var fake = new FakePlatform();
        var snapshot = fake.Screen with
        {
            Controls =
            [
                Control("c1", "Files", [0, 0, 900, 900], "Window"), Control("c2", "Delete", [500, 100, 60, 30]), Control("c3", "Delete", [500, 140, 60, 30]),
                Control("c4", "Delete", [500, 180, 60, 30]), Control("c5", "Upload", [10, 10, 60, 30]),
            ],
        };
        Assert.Equal([2, 5], ImageMarks.Pick(snapshot, max: 2).Select(m => m.Number));
        Assert.Equal([2, 3, 5], ImageMarks.Pick(snapshot, max: 3).Select(m => m.Number));
        Assert.Equal([2, 3, 4, 5], ImageMarks.Pick(snapshot, max: 9).Select(m => m.Number));
    }

    private sealed class Moved(int[] now) : IPointer
    {
        public nint WindowAt(int x, int y) => 1;
        public bool Click(int x, int y) => true;
        public IReadOnlyList<int>? WindowRect(nint window) => now;
        public IReadOnlyList<int>? VisibleRect(nint window) => now;
    }
}
