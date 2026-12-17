using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Understand.Config;

namespace Assistant.Voice.Tests;

/// <summary>Feedback experiment 1, step 4: the panel drawn off screen (no window is shown).</summary>
public class FeedbackPanelTests
{
    /// <summary>A field where everything typed is found; nothing is pressed.</summary>
    private sealed class Field : IDocumentText
    {
        public string Text { get; set; } = "";
        public object Element { get; } = new();
        public DocumentRead? ReadFocused() => new(Element, "f", 1, "notepad", NoText is null ? Text : null, NoText);
        public string? NoText { get; set; }
        public string? Read(object element) => Text;
        public bool Select(object element, int start, string expected) => Text.Substring(start, expected.Length) == expected;
        public (int Start, string Text)? Selection(object element) => Picked ?? (Text.Length, "");
        public (int, string)? Picked { get; set; }
        public nint Foreground() => 1;
    }

    private static FeedbackUtterance Utterance(int id, string text, params (Doubt Doubt, double Conf)[] words)
    {
        var tokens = text.Split(' ');
        return new FeedbackUtterance
        {
            TMs = 1000, Session = "s1", UtteranceId = id, IntentId = id, App = new FeedbackApp("notepad", "Notepad"), EndReason = EndReason.Silence, Confidence = 0.2,
            Heard = tokens.Select((t, i) => new FeedbackHeardWord(t, words[i].Conf, i == tokens.Length - 1)).ToList(), TypedText = text,
            Typed = tokens.Select((t, i) => new FeedbackTypedWord(t, [i], words[i].Conf, words[i].Doubt, i == tokens.Length - 1)).ToList(),
            Dropped = [], BoostedText = null, UnboostedText = null, UnboostedMs = null, Status = ActionStatus.Done,
        };
    }

    private static async Task<DocumentTracker> Sample(Field? field = null)
    {
        field ??= new Field();
        var tracker = new DocumentTracker(field, new FeedbackConfig(), new FixedClock(), TimeSpan.FromMilliseconds(50));
        async Task Type(int id, string text, string typed, params (Doubt, double)[] words)
        {
            await tracker.BeforeTypingAsync();
            field.Text += typed;
            await tracker.AfterTypingAsync(Utterance(id, text, words));
        }
        await Type(1, "Call Rahl on Friday.", "Call Rahl on Friday.", (Doubt.None, 0.95), (Doubt.Red, 0.21), (Doubt.None, 0.9), (Doubt.Yellow, 0.48));
        await Type(2, "Send 5 lakh to Priya.", " Send 5 lakh to Priya.", (Doubt.None, 0.9), (Doubt.Yellow, 0.55), (Doubt.Red, 0.12), (Doubt.None, 0.9), (Doubt.None, 0.88));
        await tracker.MarkAsync(new WordRef(1, 1, 1), wrong: true);
        await tracker.MarkAsync(new WordRef(1, 1, 3), wrong: false);
        await tracker.DeleteAsync(new WordRef(2, 2, 2), _ =>
        {
            field.Text = field.Text.Replace(" lakh", " ");
            field.Text = field.Text.Replace("5  to", "5 to");
            return Task.FromResult(true);
        });
        field.NoText = "notepad gives no text pattern for this field";
        await Type(3, "See you soon.", " See you soon.", (Doubt.None, 0.9), (Doubt.Yellow, 0.31), (Doubt.None, 0.9));
        return tracker;
    }

    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                failed = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null) throw new InvalidOperationException("on the STA thread", failed);
        return result;
    }

    [Fact]
    public async Task The_panel_says_what_to_do_while_a_word_is_selected()
    {
        var field = new Field();
        var tracker = await Sample(field);
        field.NoText = null;
        field.Picked = (field.Text.IndexOf("Friday.", StringComparison.Ordinal), "Friday.");
        bool Hint() => OnSta(() =>
        {
            var window = new PanelWindow(new PanelOptions(tracker, new FeedbackConfig(), _ => Task.FromResult(PanelResult.Done)));
            window.Refresh();
            var bottom = (StackPanel)((DockPanel)window.Content).Children[1];
            return bottom.Children.OfType<TextBlock>().Single(t => t.Text == "Selected: say the right word, type it, or press Delete").Visibility == Visibility.Visible;
        });

        Assert.False(Hint());
        Assert.Equal(PanelResult.Done, await tracker.SelectAsync(new WordRef(1, 1, 3)));
        Assert.True(Hint());
        field.Picked = null; // clicked elsewhere
        await tracker.PollAsync();
        Assert.False(Hint());
    }

    [Fact]
    public async Task The_panel_shows_each_word_with_its_doubt_and_state()
    {
        var tracker = await Sample();

        var (chips, png) = OnSta(() =>
        {
            var window = new PanelWindow(new PanelOptions(tracker, new FeedbackConfig(), _ => Task.FromResult(PanelResult.Done)));
            window.Refresh();
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            content.Measure(new Size(440, double.PositiveInfinity));
            content.Arrange(new Rect(new Size(440, content.DesiredSize.Height)));
            var bitmap = new RenderTargetBitmap(440, (int)Math.Ceiling(content.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
            var back = new Border { Background = Brushes.White, Child = content };
            back.Measure(new Size(440, double.PositiveInfinity));
            back.Arrange(new Rect(new Size(440, content.DesiredSize.Height)));
            bitmap.Render(back);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var path = Path.Combine(AppContext.BaseDirectory, "feedback-panel.png");
            using (var file = File.Create(path)) encoder.Save(file);
            var texts = Texts(back).ToList();
            return (texts, path);
        });

        Assert.True(File.Exists(png));
        Assert.Contains("Rahl ✗", chips);
        Assert.Contains("Friday. ✓", chips);
        Assert.Contains("lakh", chips);   // struck through, still shown
        Assert.Contains("notepad gives no text pattern for this field", string.Join("|", chips));
        Assert.Equal(PanelResult.Done, tracker.Utterances.Count == 3 ? PanelResult.Done : PanelResult.Failed);
    }

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock t) yield return string.Concat(t.Inlines.Select(r => (r as System.Windows.Documents.Run)?.Text));
            foreach (var deeper in Texts(child)) yield return deeper;
        }
    }
}
