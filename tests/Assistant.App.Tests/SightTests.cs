using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Step 7: everything can be seen, in high contrast and on small screens.</summary>
public class SightTests
{
    public static TheoryData<string> Screens => SettingsTests.Screens;

    /// <summary>Tints are the window's own colour in high contrast, so what is selected needs a border of 2 px or a full colour.</summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public void What_is_selected_is_seen_in_high_contrast(string name) => Wpf.Run(() =>
    {
        using var contrast = new HighContrast();
        using var errors = new WpfErrors();
        using var stage = Open(name);
        var highlight = SystemColors.HighlightColor;
        // All of it has to look different: a small bar at its side is not enough. A tick box is only its own small square.
        foreach (var button in Look.All<ToggleButton>(stage.View).Where(b => b is { IsChecked: true, Focusable: true }))
            Assert.True(
                Look.All<Border>(button).Any(b => (b.ActualWidth >= button.ActualWidth - 1 || button is CheckBox) && (Is(b.Background) || (Is(b.BorderBrush) && b.BorderThickness.Left >= 2))),
                $"{NameOf(button)} is selected, but it does not look like it");
        foreach (var tab in Look.All<TabItem>(stage.View).Where(t => t.IsSelected)) Assert.Contains(Look.All<Border>(tab), b => Is(b.Background) && b.ActualHeight >= 2);
        // Text is in one of the user's own two colours, or on the highlight.
        foreach (var text in Look.All<TextBlock>(stage.View).Where(t => t.Text.Length > 0 && t.TemplatedParent is not AppTile))
            Assert.Contains(((SolidColorBrush)text.Foreground).Color, (Color[])[SystemColors.WindowTextColor, SystemColors.HighlightTextColor, highlight]);
        errors.AssertNone();

        bool Is(Brush? brush) => brush is SolidColorBrush { Color: var color } && color == highlight;
    });

    /// <summary>
    /// No text is cut off or runs out of the window: at each scale, in the smallest window, and on a low screen. A screen of
    /// 1920 x 1080 at 200% has room for only about 960 x 500.
    /// </summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public void Nothing_is_cut_off(string name) => Wpf.Run(() =>
    {
        var screen = ScreenList.Find(name)!;
        var wrong = new List<string>();
        foreach (var scale in (double[])[1, 1.5, 2])
        {
            using var stage = new Stage(screen.Draw!(), screen.Width, screen.Height, scale);
            foreach (var size in (Size[])[new(screen.Width, screen.Height), new(Math.Min(screen.Width, 960), Math.Min(screen.Height, 640)), new(Math.Min(screen.Width, 960), 500)])
            {
                stage.Resize(size.Width, size.Height);
                wrong.AddRange(CutOff(stage.View).Select(w => $"{size} at {scale:P0}: {w}"));
            }
        }
        Assert.Equal([], wrong.Distinct());
    });

    [Fact]
    public void The_menu_can_be_scrolled_on_a_low_screen() => Wpf.Run(() =>
    {
        using var stage = new Stage(new MainView(), 960, 500);
        var pages = Look.All<ScrollViewer>(stage.View).Single(s => NameOf(s) == "Pages");
        Assert.True(pages.ScrollableHeight > 0);
        // The person stays at the bottom, and is not over the pages.
        var person = Look.All<RadioButton>(stage.View).Single(b => NameOf(b) == "Priya");
        Assert.True(Look.Bounds(person, stage.View).Bottom <= 500 && Look.Bounds(pages, stage.View).Bottom <= Look.Bounds(person, stage.View).Top);

        // The page that is open is always in view.
        ((MainView)stage.View).Shell.Open("settings/10-updates");
        Stage.Wait();
        stage.View.UpdateLayout();
        var updates = Look.Bounds(Look.All<RadioButton>(stage.View).Single(b => NameOf(b) == "Updates"), stage.View);
        Assert.True(updates.Bottom <= Look.Bounds(pages, stage.View).Bottom + 0.5, $"{updates}");

        stage.Resize(960, 640);
        Assert.Equal(0, pages.ScrollableHeight);
    });

    [Fact]
    public void Windows_are_not_larger_than_the_screen() => Wpf.Run(() =>
    {
        var room = SystemParameters.WorkArea;
        foreach (var name in (string[])["settings/01-home", "settings/16-change-gestures", "settings/15-edit-a-word", "set-up/01-welcome"])
        {
            var window = WindowFor(name);
            Assert.True(window.Width <= room.Width && window.Height <= room.Height && window.MinWidth <= room.Width && window.MinHeight <= room.Height, name);
            window.Close();
        }
    });

    private static IEnumerable<string> CutOff(FrameworkElement view)
    {
        foreach (var text in Look.All<TextBlock>(view).Where(t => t.Text.Length > 0))
        {
            var words = new FormattedText(text.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, 1);
            var room = text.ActualWidth;
            if (text.TextWrapping == TextWrapping.NoWrap && words.WidthIncludingTrailingWhitespace > room + 1) yield return $"\"{text.Text}\" needs {words.Width:0} and has {room:0}";
            // One word that is wider than its place would be cut too.
            if (text.TextWrapping != TextWrapping.NoWrap && words.MinWidth > room + 1) yield return $"\"{text.Text}\" has a word that does not fit in {room:0}";
            foreach (var cut in Cuts(text)) yield return $"\"{text.Text}\" is cut off by {cut}";

            var at = Look.Bounds(text, view);
            if (at.Left < 0 || at.Right > view.ActualWidth + 0.5) yield return $"\"{text.Text}\" runs out of the window";
            // Below the edge is fine only when it can be scrolled to.
            if (at.Bottom > view.ActualHeight + 0.5 && Parent<ScrollViewer>(text) is not { ScrollableHeight: > 0 }) yield return $"\"{text.Text}\" is below the window";
        }
    }

    /// <summary>
    /// The elements that cut something off a text. WPF gives a text that is too large all the room it asks for, and then
    /// something around it, or the text itself, cuts it without a word.
    /// </summary>
    private static IEnumerable<string> Cuts(FrameworkElement text)
    {
        for (DependencyObject? at = text; at is FrameworkElement around; at = VisualTreeHelper.GetParent(at))
        {
            var place = around == text ? new Rect(text.RenderSize) : Look.Bounds(text, around);
            var room = LayoutInformation.GetLayoutClip(around)?.Bounds ?? Rect.Empty;
            if (around.ClipToBounds || around is ScrollContentPresenter) room = room.IsEmpty ? new Rect(around.RenderSize) : Rect.Intersect(room, new Rect(around.RenderSize));
            if (room.IsEmpty) continue;
            // What is below or above the edge of something that scrolls is not cut off.
            var scrolls = around is ScrollContentPresenter;
            if (place.Left < room.Left - 1 || place.Right > room.Right + 1 || (!scrolls && (place.Top < room.Top - 1 || place.Bottom > room.Bottom + 1))) yield return $"{around.GetType().Name} ({place} in {room})";
            if (scrolls) yield break;
        }
    }

    private static T? Parent<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T found) return found;
        return null;
    }

    /// <summary>The app's colours are those for high contrast, as long as this lives.</summary>
    internal sealed class HighContrast : IDisposable
    {
        private readonly ResourceDictionary _before = Wpf.App.Resources.MergedDictionaries.Single(d => d.MergedDictionaries.Count == 0 && d.Contains("Brush.Primary.Base"));

        public HighContrast() => Swap(_before, ThemeManager.Load(ColorSet.HighContrast), out _now);

        private readonly ResourceDictionary _now;

        public void Dispose() => Swap(_now, _before, out _);

        private static void Swap(ResourceDictionary from, ResourceDictionary to, out ResourceDictionary now)
        {
            var all = Wpf.App.Resources.MergedDictionaries;
            all[all.IndexOf(from)] = now = to;
        }
    }
}
