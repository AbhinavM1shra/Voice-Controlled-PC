using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// 28 Dec 2026: the bar lies at the top of the screen, over the tabs and the toolbar of a browser, and 9 clicks on what is under it were
/// refused as covered. A click now goes through the bar, but not through a window of another app.
/// </summary>
public class ThroughTheBarTests
{
    private const int Bar = 7;

    /// <summary>The bar over everything, and below it window <see cref="Below"/>.</summary>
    private sealed class FakePointer(bool canPass = true) : IPointer
    {
        public nint Below { get; set; } = 1;
        public bool Passing { get; private set; }
        /// <summary>Where it clicked, and which window took it.</summary>
        public List<(int X, int Y, nint Window)> Clicks { get; } = [];

        public nint WindowAt(int x, int y) => Passing ? Below : Bar;

        public bool Click(int x, int y)
        {
            Clicks.Add((x, y, WindowAt(x, y)));
            return true;
        }

        public IDisposable? LetThrough(nint window)
        {
            if (window != Bar || !canPass) return null;
            Passing = true;
            return new Closed(this);
        }

        public IReadOnlyList<int>? WindowRect(nint window) => [0, 0, 900, 900];

        private sealed class Closed(FakePointer pointer) : IDisposable
        {
            public void Dispose() => pointer.Passing = false;
        }
    }

    private sealed class GridOverlay : INumberOverlay
    {
        public bool IsShown => true;
        public bool GridShown => true;
        public void Show(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers) { }
        public void Hide() { }
    }

    private static async Task<ActionResult> Run(FakePointer pointer, Intent intent, FakePlatform? fake = null)
    {
        fake ??= new FakePlatform();
        fake.Screen = fake.Screen with
        {
            Controls = [new ControlInfo("c1", "Message", "Window", "", [0, 0, 900, 900], [ControlPattern.Window], true), new ControlInfo("c2", "Pricing", "Text", "", [400, 10, 100, 16], [], true) { Source = PerceptionFusion.SourceOcr }],
        };
        fake.Windows.Add(Bar, Environment.ProcessId, "Assistant.Voice", "Voice control");
        var grid = new MouseGrid();
        grid.Start(1, [0, 0, 900, 900]);
        var platform = fake.Platform with { Pointer = pointer, Grid = grid, Overlay = new GridOverlay() };
        using var run = new TestExecutor(HandlerSet.Create(platform), screen: new StaticScreen(fake.Screen));
        return await run.Executor.Run(intent).WaitAsync(TimeSpan.FromSeconds(5));
    }

    public static TheoryData<string, Intent, int, int> Clicks => new()
    {
        { "text read off the screen", Intents.Command(IntentAction.Invoke, target: new IntentTarget("c2", "Pricing", "Text", "Outlook")), 450, 18 },
        { "a point the model saw", Intents.Command(IntentAction.ClickNumber, args: new JsonObject { ["point"] = new JsonArray(500, 20), ["name"] = "the tick", ["vision"] = "point" }), 500, 20 },
        { "a square of the grid", Intents.Command(IntentAction.ClickNumber, args: new JsonObject { ["number"] = 2, ["amount"] = 2, ["grid"] = true, ["zoom"] = false }), 450, 150 },
    };

    [Theory]
    [MemberData(nameof(Clicks))]
    public async Task A_click_under_the_bar_reaches_the_app(string what, Intent intent, int x, int y)
    {
        var pointer = new FakePointer();
        var result = await Run(pointer, intent);
        Assert.True(result.Status == ActionStatus.Done, $"{what}: {result.Error}");
        Assert.Equal([(x, y, (nint)1)], pointer.Clicks);
        Assert.False(pointer.Passing); // and the bar takes clicks again
    }

    [Theory]
    [MemberData(nameof(Clicks))]
    public async Task Not_when_another_app_lies_under_the_bar(string what, Intent intent, int x, int y)
    {
        var fake = new FakePlatform();
        fake.Windows.Add(8, 300, "Teams", "Meeting");
        var pointer = new FakePointer { Below = 8 };
        var result = await Run(pointer, intent, fake);
        Assert.True(result.Error == ActionErrors.TargetGone, $"{what} at {x},{y}: {result.Status}");
        Assert.Empty(pointer.Clicks);
        Assert.False(pointer.Passing);
    }

    [Theory]
    [MemberData(nameof(Clicks))]
    public async Task Nor_when_Windows_does_not_let_it_through(string what, Intent intent, int x, int y)
    {
        var pointer = new FakePointer(canPass: false);
        var result = await Run(pointer, intent);
        Assert.True(result.Error == ActionErrors.TargetGone, $"{what} at {x},{y}: {result.Status}");
        Assert.Empty(pointer.Clicks);
    }
}
