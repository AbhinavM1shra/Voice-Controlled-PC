using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Assistant.App.Screens;
using Assistant.Feedback;

namespace Assistant.App.Tests;

/// <summary>Stage 6: finding, selecting and placing words in a real text box, through UI Automation, on the hidden desktop.</summary>
public sealed class DocumentTextTests
{
    private const string Line = "Remind Ramon about the meeting in room Buddha.\n";

    [Theory]
    [InlineData(1)]
    [InlineData(600)]
    public void Words_are_found_in_a_short_and_in_a_long_text(int lines)
    {
        var (window, box) = Wpf.Run(() =>
        {
            var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 16, Text = string.Concat(Enumerable.Repeat(Line, lines)) };
            var w = new Window { Width = 500, Height = 300, Content = text, ShowActivated = false, ShowInTaskbar = false };
            w.Show();
            text.CaretIndex = text.Text.Length;
            text.ScrollToEnd();
            Stage.Wait();
            return (w, text);
        });
        var handle = Wpf.Run(() => new WindowInteropHelper(window).Handle);
        using var docs = new UiaDocumentText(Wpf.MoveToHiddenDesktop);
        DocumentRead? read = null;
        LiveAppTests.Until(() => (read = docs.ReadWindow(handle))?.Text is not null); // WPF starts UI Automation with the first question
        try
        {
            var all = read!.Text!;
            var end = all.Length;
            Assert.Equal((end, ""), docs.Selection(read.Element));
            var last = all.LastIndexOf("Ramon", StringComparison.Ordinal);

            Assert.True(docs.Select(read.Element, last, "Ramon"));
            Assert.Equal((last, "Ramon"), docs.Selection(read.Element));
            Assert.False(docs.Select(read.Element, last + 1, "Ramon")); // another text is there: nothing is selected
            Assert.Equal((last, "Ramon"), docs.Selection(read.Element));

            var place = Assert.Single(docs.Places(read.Element, last, "Ramon")!);
            var real = Wpf.Run(() =>
            {
                var first = box.PointToScreen(box.GetRectFromCharacterIndex(box.Text.LastIndexOf("Ramon", StringComparison.Ordinal)).TopLeft);
                return (first.X, first.Y);
            });
            Assert.True(Math.Abs(place.X - real.X) < 3 && Math.Abs(place.Y - real.Y) < 4, $"{place} and {real}");
            Assert.Null(docs.Places(read.Element, last, "Rahul"));
            // Scrolled away it has no place.
            if (lines > 1) Assert.Empty(docs.Places(read.Element, 7, "Ramon")!);

            // Two words at once, for the marks under them, and the first of all, which may be scrolled away.
            var room = all.LastIndexOf("Buddha.", StringComparison.Ordinal);
            var held = docs.Hold(read.Element, [(7, "Ramon"), (last, "Ramon"), (room, "Buddha.")])!;
            Assert.Equal(place, Assert.Single(held.Boxes[1]));
            Assert.Equal(docs.Places(read.Element, room, "Buddha."), held.Boxes[2]);
            Assert.Equal(lines > 1 ? 0 : 1, held.Boxes[0].Count);
            Assert.True(held.IsStill());
            Assert.Null(docs.Hold(read.Element, [(last, "Ramon"), (room, "Buddhas")]));
            Wpf.Run(() =>
            {
                box.LineUp();
                box.Width = 400;
                Stage.Wait();
            });
            Assert.False(held.IsStill());

            Assert.True(docs.PutCaret(read.Element, end, 0));
            Assert.Equal((end, ""), docs.Selection(read.Element));
            Assert.True(docs.PutCaret(read.Element, last + 2, 3));
            Assert.Equal((last + 2, "mon"), docs.Selection(read.Element));
            Assert.False(docs.PutCaret(read.Element, end + 50, 0));
        }
        finally
        {
            Wpf.Run(window.Close);
        }
    }
}
