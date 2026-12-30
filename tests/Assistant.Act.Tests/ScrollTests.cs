using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// 29 Dec 2026: "scroll down" moved one line, at most a few when a number was said, could move the list at the side of the
/// window, and did nothing where no Scroll pattern is.
/// </summary>
public sealed class ScrollTests
{
    /// <summary>The mouse over a window of 1000 x 1000 that is in front, unless something covers the spot.</summary>
    private sealed class Mouse(FakePlatform fake) : IPointer
    {
        public List<(int X, int Y, int Notches)> Wheels { get; } = [];
        /// <summary>Another window lies over the point.</summary>
        public Func<int, int, bool> Covered { get; set; } = (_, _) => false;
        public bool Refuses { get; set; }

        public nint WindowAt(int x, int y) => Covered(x, y) ? 77 : fake.Windows.ForegroundHandle;
        public bool Click(int x, int y) => false;
        public IReadOnlyList<int>? WindowRect(nint window) => [0, 0, 1000, 1000];

        public bool Wheel(int x, int y, int notches)
        {
            if (Refuses) return false;
            Wheels.Add((x, y, notches));
            return true;
        }
    }

    private static (FakePlatform Fake, Mouse Mouse) Window()
    {
        var fake = new FakePlatform();
        var mouse = new Mouse(fake);
        fake.Pointer = mouse;
        return (fake, mouse);
    }

    private static async Task<ActOutcome> Scroll(FakePlatform fake, string direction = "down", int? amount = null, bool toEnd = false)
    {
        var args = new JsonObject { ["direction"] = direction };
        if (amount is { } n) args["amount"] = n;
        if (toEnd) args[ScrollHandler.ToEndArg] = true;
        return await new ScrollHandler(fake.Platform).ExecuteAsync(fake.Context(Intents.Command(IntentAction.Scroll, args: args)), CancellationToken.None);
    }

    [Fact]
    public async Task Without_a_number_it_moves_half_of_what_shows()
    {
        var fake = new FakePlatform();
        fake.Body.VerticalScrollPercent = 0;
        fake.Body.VerticalViewSize = 20; // a fifth of the page shows: four more to go, so half a view is an eighth of the way

        var down = await Scroll(fake);
        var up = await Scroll(fake, "up");

        Assert.Equal(["ScrollTo:12.5", "ScrollTo:0"], fake.Body.Calls);
        Assert.Equal((ActionStatus.Done, "0", "12.5"), (down.Status, down.StateBefore, down.StateAfter));
        Assert.Equal(ActionStatus.Done, up.Status);
    }

    [Theory]
    [InlineData(2, "ScrollTo:2.5")]
    [InlineData(10, "ScrollTo:12.5")]
    [InlineData(20, "ScrollTo:25")]
    [InlineData(36, "ScrollTo:45")]          // "two pages"
    [InlineData(5000, "ScrollTo:100")]       // never further than it goes
    public async Task A_number_is_that_many_twentieths_of_what_shows(int amount, string expected)
    {
        var fake = new FakePlatform();
        fake.Body.VerticalScrollPercent = 0;
        fake.Body.VerticalViewSize = 20;

        await Scroll(fake, amount: amount);

        Assert.Equal([expected], fake.Body.Calls);
    }

    [Theory]
    [InlineData("down", 40, "ScrollTo:100")]
    [InlineData("up", 40, "ScrollTo:0")]
    public async Task All_the_way_in_one_go(string direction, double from, string expected)
    {
        var fake = new FakePlatform();
        fake.Body.VerticalScrollPercent = from;
        fake.Body.VerticalViewSize = 5;

        var outcome = await Scroll(fake, direction, toEnd: true);

        Assert.Equal([expected], fake.Body.Calls);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Null(outcome.Undo);
        Assert.Equal(ActionStatus.Already, (await Scroll(fake, direction, toEnd: true)).Status);
    }

    [Fact]
    public async Task What_only_knows_steps_gets_steps()
    {
        var fake = new FakePlatform();
        fake.Body.VerticalScrollPercent = 0;
        fake.Body.VerticalViewSize = 20;
        fake.Body.IgnoresPlaces = true;

        var outcome = await Scroll(fake, amount: 2);

        Assert.Equal(["ScrollTo:2.5", "ScrollDown", "ScrollDown"], fake.Body.Calls);
        Assert.Equal(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public async Task A_window_is_never_sent_hundreds_of_steps()
    {
        var fake = new FakePlatform();
        fake.Body.VerticalScrollPercent = 0;
        fake.Body.ScrollStep = 0.1;
        fake.Body.IgnoresPlaces = true;

        await Scroll(fake, amount: 200);

        Assert.Equal(50, fake.Body.Calls.Count(c => c == "ScrollDown"));
    }

    [Fact]
    public async Task The_page_in_the_middle_is_moved_and_not_the_list_at_the_side()
    {
        var (fake, _) = Window();
        var side = fake.AddControl("Chat history", "List", rect: [0, 100, 260, 900]);
        side.VerticalScrollPercent = 0;
        var page = fake.AddControl("Conversation", "Group", rect: [260, 100, 740, 700]);
        page.VerticalScrollPercent = 50;
        var words = fake.AddControl("some words", "Text");
        words.Parent = page;
        fake.Tree.InTheMiddle = words;

        await Scroll(fake, amount: 1);

        Assert.Equal(["ScrollDown"], page.Calls);
        Assert.Empty(side.Calls);
    }

    [Fact]
    public async Task A_small_box_counts_only_when_there_is_nothing_larger()
    {
        var (fake, _) = Window();
        fake.Body.Parent = null;
        fake.Body.VerticalScrollPercent = 0; // the box to write in, three lines high
        fake.Body.Place = [300, 850, 600, 100];
        var page = fake.AddControl("Conversation", "Group", rect: [260, 100, 740, 700]);
        page.VerticalScrollPercent = 100;
        fake.Tree.InTheMiddle = page;

        var atTheEnd = await Scroll(fake, amount: 1);
        page.VerticalScrollPercent = null;
        var alone = await Scroll(fake, amount: 1);

        Assert.Equal(ActionStatus.Already, atTheEnd.Status);
        Assert.Equal(ActionStatus.Done, alone.Status);
        Assert.Equal(["ScrollDown"], fake.Body.Calls);
    }

    [Theory]
    [InlineData("down", null, false, -6)] // up is positive on this branch
    [InlineData("up", null, false, 6)]
    [InlineData("down", 1, false, -1)]
    [InlineData("down", null, true, -300)]
    public async Task Where_nothing_says_how_it_scrolls_the_wheel_is_turned(string direction, int? amount, bool toEnd, int notches)
    {
        var (fake, mouse) = Window();

        var outcome = await Scroll(fake, direction, amount, toEnd);

        Assert.Equal([(500, 500, notches)], mouse.Wheels);
        Assert.Equal((ActionStatus.Done, ExecMethod.Mouse, false), (outcome.Status, outcome.Method, outcome.Verified));
    }

    [Fact]
    public async Task The_wheel_is_never_turned_over_another_window_or_the_desktop()
    {
        var (fake, mouse) = Window();
        mouse.Covered = (x, y) => y == 500;
        await Scroll(fake);
        Assert.Equal([(500, 700, -6)], mouse.Wheels);

        mouse.Covered = (_, _) => true;
        Assert.Equal(ActionErrors.PatternMissing, (await Scroll(fake)).Error);

        mouse.Covered = (_, _) => false;
        fake.Windows.Add(9, 900, "explorer", "Program Manager", "Progman");
        fake.Windows.ForegroundHandle = 9;
        Assert.NotEqual(ActionStatus.Done, (await Scroll(fake)).Status);
        Assert.Single(mouse.Wheels);
    }
}
