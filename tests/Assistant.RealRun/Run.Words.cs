using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Assistant.Bar;
using Point = System.Windows.Point;

namespace Assistant.RealRun;

/// <summary>The rows about the panel, the marks and the cards.</summary>
internal sealed partial class Run
{
    /// <summary>With names and noise, so that it is unsure of some words.</summary>
    private static readonly string[] Unsure =
    [
        "Remind Ramon about the meeting with Siobhan.", "Ask Xavier to call Doctor Nguyen tomorrow.", "The flight to Reykjavik leaves from Gdansk.", "Give the keys to Oisin and Niamh.",
        "Joaquin lives near the Champs Elysees.", "We met Wojciech in Ljubljana last year.", "Send the draft to Aoife and Zbigniew.", "The village of Llanfair is in Wales.",
    ];

    private async Task<string?> Panel(int number)
    {
        window.Do("move 30 170");
        await DictationModeAsync();
        await SayAsync(Pair(number, 0));
        var first = window.Text;
        await SayAsync(Pair(number, 1));
        var both = window.Text;
        if (both.Length <= first.Length) return "the second sentence did not come";
        // A word in the middle of the second sentence becomes another one, typed into the box on the card.
        var words = Pair(number, 1).TrimEnd('.', '?').Split(' ');
        var (wrong, gone) = (words[2], words[^2]);
        var caret = window.Caret;
        if (await ChooseAsync(wrong) is { } a) return a;
        ClickOn(await FindAsync<Button>(c => c.Words.Card, b => Equals(b.Content, "Fix"), "Fix"));
        ClickOn(await FindAsync<TextBox>(c => c.Words.Fix, _ => true, "the box"));
        await Task.Delay(250);
        hands.TypeIntoCard("zebra");
        hands.EnterInCard();
        await UntilAsync(() => window.Text.Contains("zebra", StringComparison.OrdinalIgnoreCase), 5, $"\"{wrong}\" to become \"zebra\"");
        await QuietAsync();
        var second = both[first.Length..];
        var expected = first + Replace(second, wrong, "zebra");
        if (window.Text != expected) return $"after Fix: \"{window.Text}\", and it should be \"{expected}\"";
        await Task.Delay(300);
        if (window.Caret != (expected.Length, 0) && window.Caret.Start - expected.Length != caret.Start - both.Length) return $"after Fix the caret is at {window.Caret} of {expected.Length}, and it was at {caret} of {both.Length}";
        if (await ChooseAsync(gone) is { } b2) return b2;
        ClickOn(await FindAsync<Button>(c => c.Words.Card, b => Equals(b.Content, "Remove"), "Remove"));
        await UntilAsync(() => !window.Text[first.Length..].Contains(gone, StringComparison.OrdinalIgnoreCase), 5, $"\"{gone}\" to go");
        await QuietAsync();
        await Task.Delay(300);
        expected = first + Replace(Replace(second, wrong, "zebra"), " " + gone, "");
        if (window.Text != expected) return $"after Remove: \"{window.Text}\", and it should be \"{expected}\"";
        if (window.Caret != (expected.Length, 0)) return $"after Remove the caret is at {window.Caret} of {expected.Length}";
        await SayAsync("scratch that");
        if (window.Text.TrimEnd() != first.TrimEnd()) return $"after \"scratch that\": \"{window.Text}\", and it should be \"{first}\"";
        await SayAsync(Pair(number + 3, 0));
        return Same($"{Pair(number, 0)} {Pair(number + 3, 0)}", "after dictating on") ?? NoClicks();

        static string Replace(string text, string from, string to) => System.Text.RegularExpressions.Regex.Match(text, $@"(?<!\w(?=\w)){System.Text.RegularExpressions.Regex.Escape(from)}(?!\w)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } at ? text[..at.Index] + to + text[(at.Index + from.Length)..] : text;
    }

    /// <summary>Clicks a word on the panel, in the newest dictation.</summary>
    private async Task<string?> ChooseAsync(string word)
    {
        ClickOn(await FindAsync<WordView>(c => c.Words.Card, v => Texts(v).Trim('.', ',', '?').Equals(word, StringComparison.OrdinalIgnoreCase), $"the word \"{word}\" on the panel"));
        await Task.Delay(300);
        return Bar.Ask(c => c.Words.Card.Chosen) is null ? $"\"{word}\" is not chosen" : null;
    }

    private async Task<T> FindAsync<T>(Func<BarControl, DependencyObject?> within, Func<T, bool> which, string what) where T : FrameworkElement
    {
        T? found = null;
        await UntilAsync(() => (found = Bar.Ask(c => within(c) is { } root ? All<T>(root).FirstOrDefault(t => t.IsVisible && t.ActualWidth > 0 && which(t)) : null)) is not null, 5, what);
        await Task.Delay(150); // it is in its place
        return found!;
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var part = VisualTreeHelper.GetChild(root, i);
            if (part is T it) yield return it;
            foreach (var inner in All<T>(part)) yield return inner;
        }
    }

    // ---- The marks ----------------------------------------------------------------------------------------------------

    private async Task<string?> UnderTheWords(int number)
    {
        // The dictation goes into the middle of a letter, so that there is something to scroll to on both sides.
        var above = string.Concat(Enumerable.Range(1, 30).Select(i => $"This is line number {i} of the letter.\\n"));
        window.Do("move 30 170", $"text {above}{string.Concat(Enumerable.Repeat("\\n", 6))}", $"caret {above.Replace("\\n", "\r\n").Length}", "scrollby 1000");
        await DictationModeAsync();
        voices.Noise = 0.90;
        try
        {
            // At times it is sure of all the words, also of the wrong ones. Then there is nothing to mark, and it hears one more.
            for (var i = 0; i < 2 || i < 6 && WhyNone() == Sure; i++) await SayAsync(Unsure[(number + 1 + i * 3) % Unsure.Length]);
        }
        finally
        {
            voices.Noise = 0;
        }
        if (await MarksAsync() is { } a)
        {
            Picture($"i{number}-wrong");
            return $"at first: {a}";
        }
        Picture($"i{number}-1");
        var before = window.Words.Count > 0 ? window.Words[^1] : default;
        window.Do("scrollby -30");
        await Task.Delay(300);
        window.Do();
        var after = window.Words.FirstOrDefault(w => w.Start == before.Start);
        if (after.At.Y <= before.At.Y) return $"it did not scroll: {before.At} to {after.At}";
        if (await MarksAsync() is { } b) return $"after scrolling: {b}";
        Picture($"i{number}-2");
        var place = window.Place("Message");
        window.Do($"move {60 + 10 * number} 190");
        // It has answered before Windows has really moved it.
        await UntilAsync(() =>
        {
            window.Do();
            return window.Place("Message") is var at && (at.X, at.Y) != (place.X, place.Y);
        }, 5, "the window to move");
        await Task.Delay(300);
        if (await MarksAsync() is { } c2) return $"after moving: {c2}";
        Picture($"i{number}-3");
        return NoClicks();
    }

    /// <summary>Each line is under a word, from its beginning to its end, on a picture of the window; and nowhere else in the box is one.</summary>
    private async Task<string?> MarksAsync()
    {
        string? wrong = null;
        // They are looked for about eight times a second, and are gone while something moves.
        for (var w = Stopwatch.StartNew(); w.Elapsed.TotalSeconds < 4; await Task.Delay(150))
        {
            LookOut();
            wrong = Look();
            if (wrong is null) return null;
        }
        return wrong;

        string? Look()
        {
            if (Bar.Ask(c => c.Marks.IsShown ? Program.Hidden<WordMarks>(c.Marks, "_marks") : null)?.Marks is not { } marks) return $"no marks are shown: {WhyNone()}";
            window.Do();
            var (words, box) = (window.Words, window.Place("Message"));
            using var picture = Shot(box);
            var under = new List<string>();
            foreach (var word in words)
            {
                var line = Line(picture, box, word.At);
                var mark = marks.Any(m => Math.Abs(m.X - word.At.X) <= 3 && Math.Abs(m.Y + m.Height - word.At.Y - word.At.Height) <= 3);
                if (line >= 0.4) under.Add(word.Word);
                if (mark != line >= 0.4) return $"\"{word.Word}\": {(mark ? "it should have a line" : "it has a line")}, and on the picture {line:P0} of it is one";
            }
            if (under.Count != marks.Count) return $"{marks.Count} marks, and {under.Count} words with a line";
            _steps.Add($"{under.Count} lines, under {string.Join(" ", under)}");
            return under.Count == 0 ? Sure : null;
        }
    }

    private const string Sure = "it was sure of every word";

    /// <summary>What the marks have to go by: whether any word is unsure, and how long the box takes to answer. The slow ones get no marks.</summary>
    private string WhyNone()
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        if (Session.Dictated is not { } dictated || Program.Hidden<object?>(dictated, "_following") is not { } following) return "nothing is followed";
        var tracker = (Assistant.Feedback.DocumentTracker)following.GetType().GetProperty("Tracker", Any)!.GetValue(following)!;
        if (tracker.Utterances.FirstOrDefault(u => u.NotFollowed is not null) is { } lost) return $"not followed, {lost.NotFollowed}";
        if (tracker.MarkedInFront() is not { } marked) return Sure;
        var watch = Stopwatch.StartNew();
        var held = tracker.Hold(marked);
        var holding = watch.ElapsedMilliseconds;
        watch.Restart();
        var still = held?.IsStill();
        return $"{marked.Words.Count} unsure words, held {(held is null ? "not" : $"with {held.Boxes.Count(b => b.Count > 0)} places")} in {holding} ms, still {still} in {watch.ElapsedMilliseconds} ms";
    }

    /// <summary>When the list closes, and what the bar was told then; null for as long as it is open.</summary>
    private Func<string?> WhenItCloses()
    {
        var (since, told) = (Stopwatch.StartNew(), (string?)null);
        var before = "";
        return () => told ??= Bar.Ask(c =>
        {
            var now = $"{c.Facts.News?.ToString() ?? "no news"}, {c.View.Message.IsVisible}, mouse over it {c.View.IsMouseOver}, question {c.Facts.Question is not null}, in vain {c.Facts.InVain is not null}, bar {Program.Hidden<BarWishes>(c, "_wishes").IsShown}, last {c.Facts.Lines.FirstOrDefault()}";
            if (Program.Hidden<OpenList>(c, "_open") == OpenList.Help && c.Cards.Card is ListCard)
            {
                before = now;
                return null;
            }
            return $"after {since.ElapsedMilliseconds} ms, open {Program.Hidden<OpenList>(c, "_open")}; before: {before}; then: {now}";
        });
    }

    /// <summary>How much of the word's lower edge has the colour of a mark. A dotted line has it for half.</summary>
    private static double Line(Bitmap picture, (int X, int Y, int, int) box, (int X, int Y, int Width, int Height) word)
    {
        var best = 0;
        for (var y = word.Y + word.Height - 6; y <= word.Y + word.Height + 3; y++)
        {
            var marked = 0;
            for (var x = word.X; x < word.X + word.Width; x++)
            {
                var (px, py) = (x - box.X, y - box.Y);
                if (px < 0 || py < 0 || px >= picture.Width || py >= picture.Height) continue;
                var c = picture.GetPixel(px, py);
                if (Near(c, 0xD0, 0x72, 0x06) || Near(c, 0xDF, 0x2E, 0x3C)) marked++;
            }
            best = Math.Max(best, marked);
        }
        return best / (double)Math.Max(1, word.Width);

        static bool Near(System.Drawing.Color c, int r, int g, int b) => Math.Abs(c.R - r) < 40 && Math.Abs(c.G - g) < 40 && Math.Abs(c.B - b) < 40;
    }

    private static Bitmap Shot((int X, int Y, int Width, int Height) of)
    {
        var picture = new Bitmap(of.Width, of.Height);
        using var draw = Graphics.FromImage(picture);
        draw.CopyFromScreen(of.X, of.Y, 0, 0, picture.Size);
        return picture;
    }

    private void Picture(string name)
    {
        var (box, top) = (window.Place("Message"), window.Place("Bold"));
        using var picture = Shot((box.X, top.Y, box.Width, box.Y + box.Height - top.Y));
        picture.Save(Path.Combine(Shots, $"{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    // ---- Clicks on the bar and a card while dictating --------------------------------------------------------------------

    /// <summary>Odd: the card with what can be said is open. Even: a question.</summary>
    private async Task<string?> WhileACardIsOpen(int number)
    {
        window.Do("move 160 170");
        var question = number % 2 == 0;
        Func<Task<string?>> closes = () => Task.FromResult<string?>(null);
        if (question)
        {
            await SayAsync("command mode");
            await SayAsync("click send", asks: true);
            if (await CardAsync() is null) return "no card";
        }
        _asking = question;
        await SayAsync("dictation mode", asks: question);
        Begin();
        if (!question)
        {
            hands.MoveTo(OnBar().X, OnBar().Y);
            await Task.Delay(500);
            ClickOn(await FindAsync<Button>(c => c.View, b => b.Name == "HelpButton", "the help button"));
            await FindAsync<ListCard>(c => c.Cards.Window, _ => true, "the card with the list");
            closes = Watching(WhenItCloses());
        }
        await SayAsync(Pair(number, 0), asks: question);
        // On the card, but on none of its buttons; and on the bar.
        if (Bar.Ask(c => c.Cards.Card) is { } card) ClickNearTop(card);
        else if (!question) return $"the card has gone: {await closes()}";
        else _steps.Add("the question had gone by itself");
        await Task.Delay(200);
        hands.Click(OnBar().X, OnBar().Y);
        await Task.Delay(200);
        if (!window.IsInFront) return "the click took the front from the window";
        await SayAsync(Pair(number, 1), asks: question);
        _asking = false;
        return Same($"{Pair(number, 0)} {Pair(number, 1)}", "two sentences") ?? NoClicks();
    }

    /// <summary>A place on the bar that is no button: its words.</summary>
    private (int X, int Y) OnBar() => Bar.Ask(c =>
    {
        var at = c.View.Message.PointToScreen(new Point(6, c.View.Message.ActualHeight / 2));
        return ((int)at.X, (int)at.Y);
    });

    private void ClickNearTop(FrameworkElement card)
    {
        var at = card.Dispatcher.Invoke(() => card.PointToScreen(new Point(card.ActualWidth / 2, 30)));
        hands.Click((int)at.X, (int)at.Y);
    }
}
