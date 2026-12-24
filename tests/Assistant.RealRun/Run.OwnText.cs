using System.Windows.Controls;
using Assistant.Act.Platform;
using Assistant.Bar;

namespace Assistant.RealRun;

/// <summary>Row k: "scratch that" and "undo" take only text away that the app has typed. What the user types by hand comes as real keys.</summary>
internal sealed partial class Run
{
    private const string ByHand = "Dear Ana, this is typed by hand. ", MoreByHand = " Yours, Krish";

    /// <summary>Twelve situations, one after another.</summary>
    private async Task<string?> OnlyItsOwnWords(int number)
    {
        var situation = (number - 1) % 12 + 1;
        var says = situation is 7 or 8 or 9 or 12 ? "undo" : "scratch that";
        hands.Type(ByHand);
        await DictationModeAsync();
        await SayAsync(Pair(number, 0));
        var both = ByHand + Pair(number, 0);
        if (Same(both, "by hand and dictated") is { } wrong) return wrong;
        var (text, subject, goes) = (both, "", false);
        switch (situation)
        {
            case 1 or 7 or 11 or 12: // nothing in between
                (text, goes) = (ByHand, true);
                break;
            case 2 or 8 or 10: // typed on by hand
                hands.Type(MoreByHand);
                text = both + MoreByHand;
                break;
            case 3: // the cursor a few letters back
                hands.Press(5, Key.Left);
                break;
            case 4: // the cursor at the beginning
                hands.Press(1, Key.Home);
                break;
            case 5 or 9: // in the other box, which has a text of its own
                var box = window.Place("Subject");
                hands.Click(box.X + box.Width / 2, box.Y + box.Height / 2);
                await Task.Delay(200);
                hands.Type(subject = $"Also by hand. {Pair(number, 0)}");
                break;
            case 6: // typed on by hand, and taken away again
                hands.Type(MoreByHand);
                hands.Press(MoreByHand.Length, Key.Backspace);
                (text, goes) = (ByHand, true);
                break;
        }
        await Task.Delay(300);
        window.Do();
        var caret = window.Caret;
        var told = Watching(() => Bar.Ask(c => c.Facts.News is Did { Kind: DidKind.Failed } did ? $"{did.Words}. {did.Why}" : null));
        if (situation == 10)
        {
            says = "the button Undo on the bar";
            ClickOn(await FindAsync<Button>(c => c.View, b => Equals(b.Content, "Undo"), "the button Undo"));
            await Task.Delay(1500);
            await QuietAsync();
        }
        else await SayAsync(says);
        await Task.Delay(300);
        window.Do();
        var why = await told();
        _steps.Add($"situation {situation}, {says}: {(why is null ? "no message" : $"\"{why}\"")}");
        if (window.Text != text) return $"after \"{says}\" in the box is \"{window.Text}\", and it should be \"{text}\"";
        if (window.Subject != subject) return $"after \"{says}\" in the other box is \"{window.Subject}\", and it should be \"{subject}\"";
        if (goes && why is not null) return "it says that nothing was taken away";
        if (situation is 11 or 12)
        {
            // And back again: this is Ctrl+Z, which must not take away what was typed by hand. What comes back is not selected, or the next words would replace it.
            var back = situation == 11 ? "undo" : "redo";
            await SayAsync(back);
            window.Do();
            if (window.Text != both) return $"after \"{back}\" in the box is \"{window.Text}\", and it should be \"{both}\"";
            if (window.Caret != (both.Length, 0)) return $"after \"{back}\" the cursor is at {window.Caret}, and not at {both.Length}";
        }
        if (goes) return NoClicks();
        if (window.Caret != caret) return $"the cursor was at {caret}, and is at {window.Caret}";
        return why is null ? "the bar says nothing" : NoClicks();
    }
}
