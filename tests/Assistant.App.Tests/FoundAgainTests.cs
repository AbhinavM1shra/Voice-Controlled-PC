using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.App.Screens;

namespace Assistant.App.Tests;

/// <summary>
/// 28 Dec 2026, live run in the Microsoft Store: "click on roblox windows" was heard, the button was chosen, and then it was "not found". A control is read
/// with its name tidied (<see cref="UiText.Clean"/>), and UI Automation finds a name only to the letter. With a real window, on the hidden desktop.
/// </summary>
public sealed class FoundAgainTests
{
    [Theory]
    [InlineData("Roblox - Windows. Average rating of 4.4 out of five stars. Owned ")] // as the Store has it
    [InlineData("  Instagram. Free  ")]
    [InlineData("Two  spaces\u00A0inside")]
    [InlineData("\uE74D Bin")] // with its icon
    [InlineData("Plain")]
    public void What_was_read_can_be_pressed(string name)
    {
        var pressed = new List<string>();
        WithButtons([name, "Another. Owned "], pressed, (tree, root, places) =>
        {
            var read = UiText.Clean(name);
            var found = tree.FindFirst(root, new ElementQuery(null, read.ToUpperInvariant(), "Button") { At = places[0] });
            Assert.NotNull(found);
            Assert.Equal(name, found.Name);
            Assert.True(found.CanInvoke);
            Assert.Equal(InvokeOutcome.Completed, found.Invoke(TimeSpan.FromSeconds(5)));
            LiveAppTests.Until(() => Wpf.Run(() => pressed.Count) == 1);
            Assert.Equal([$"0 {name}"], pressed);
            Assert.NotNull(tree.FindFirst(root, new ElementQuery(null, read, null)));
            Assert.Null(tree.FindFirst(root, new ElementQuery(null, read, "CheckBox")));
            Assert.Null(tree.FindFirst(root, new ElementQuery(null, read + " more", "Button")));
        });
    }

    /// <summary>A "Get" on every tile: the one at its place, and none when none is there.</summary>
    [Fact]
    public void Of_several_the_one_at_its_place_is_pressed() => WithButtons(["Get ", "Get ", "Get "], [], (tree, root, places) =>
    {
        foreach (var at in places)
        {
            var found = tree.FindFirst(root, new ElementQuery(null, "Get", "Button") { At = at })!;
            Assert.True(SameName.IsThere(found.Rect!, [at.X, at.Y, at.Width, at.Height]));
        }
        Assert.Null(tree.FindFirst(root, new ElementQuery(null, "Get", "Button") { At = (places[0].X, places[0].Y + 2000, places[0].Width, places[0].Height) }));
    });

    private static void WithButtons(string[] names, List<string> pressed, Action<UiaTree, IUiElement, (int X, int Y, int Width, int Height)[]> test)
    {
        var (window, handle, places) = Wpf.Run(() =>
        {
            var panel = new StackPanel();
            foreach (var (name, i) in names.Select((n, i) => (n, i)))
            {
                var button = new Button { Content = "x", Height = 40, Width = 200 };
                AutomationProperties.SetName(button, name);
                button.Click += (_, _) => pressed.Add($"{i} {name}");
                panel.Children.Add(button);
            }
            var w = new Window { Width = 400, Height = 400, Content = panel, ShowActivated = false, ShowInTaskbar = false };
            w.Show();
            Stage.Wait();
            var at = panel.Children.Cast<Button>().Select(b =>
            {
                var (from, to) = (b.PointToScreen(new Point(0, 0)), b.PointToScreen(new Point(b.ActualWidth, b.ActualHeight)));
                return ((int)from.X, (int)from.Y, (int)(to.X - from.X), (int)(to.Y - from.Y));
            }).ToArray();
            return (w, new WindowInteropHelper(w).Handle, at);
        });
        using var uia = new UiaThread(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), Wpf.MoveToHiddenDesktop);
        try
        {
            var tree = new UiaTree(uia);
            IUiElement? root = null;
            LiveAppTests.Until(() => (root = tree.FromHandle(handle)) is not null && tree.FindFirst(root, new ElementQuery(null, names[0], "Button")) is not null); // WPF starts UI Automation with the first question
            test(tree, root!, places);
        }
        finally
        {
            Wpf.Run(window.Close);
        }
    }
}
