using System.Windows.Input;
using Assistant.App.Engine;
using Assistant.App.ViewModels;

namespace Assistant.App.Cards;

/// <summary>A button on a card.</summary>
/// <param name="Run">What it does; null with pretend data. The card closes, except where it says that it stays.</param>
internal sealed record CardButton(string Words, Action? Run, bool Stays = false)
{
    /// <summary>Set by the card.</summary>
    public ICommand? Command { get; init; }
}

/// <summary>A row on a card.</summary>
/// <param name="Button">Null: there is none.</param>
/// <param name="Note">Words at the end in place of a button; empty: none.</param>
internal sealed record CardRow(string Title, string Help, CardButton? Button = null, string Note = "")
{
    public bool HasButton => Button is not null;

    public bool HasNote => Note.Length > 0;
}

/// <summary>What a card says and asks: a title, some words, perhaps rows and a tick, and one or two buttons.</summary>
internal class CardViewModel : Observable
{
    private IReadOnlyList<CardRow> _rows = [];
    private CardButton? _main, _second;
    private bool _isTicked = true, _isBusy;
    private string _says = "";

    public CardViewModel(string title, string words) => (Title, Words) = (title, words);

    public string Title { get; }

    public string Words { get; }

    /// <summary>A little wider when it has rows with buttons.</summary>
    public double Width { get; init; } = 460;

    public IReadOnlyList<CardRow> Rows
    {
        get => _rows;
        // Its own thing to say about it: a card can change while it is open.
        set
        {
            _rows = [.. value.Select(r => r with { Button = r.Button is { } button ? Ready(button) : null })];
            Changed("");
        }
    }

    public bool HasRows => Rows.Count > 0;

    /// <summary>The words next to the tick; null: there is none.</summary>
    public string? Tick { get; init; }

    public bool HasTick => Tick is not null;

    public bool IsTicked
    {
        get => _isTicked;
        set => Set(ref _isTicked, value);
    }

    /// <summary>The coloured one.</summary>
    public CardButton? Main
    {
        get => _main;
        init => _main = value is null ? null : Ready(value);
    }

    public CardButton? Second
    {
        get => _second;
        init => _second = value is null ? null : Ready(value);
    }

    public bool HasSecond => Second is not null;

    /// <summary>Something that a button has begun; the buttons are off meanwhile.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value)) Changed(nameof(CanPress));
        }
    }

    public bool CanPress => !_isBusy;

    /// <summary>How it went, under the words; empty: nothing.</summary>
    public string Says
    {
        get => _says;
        set
        {
            if (Set(ref _says, value)) Changed(nameof(HasSays));
        }
    }

    public bool HasSays => Says.Length > 0;

    /// <summary>The window closes. Set by it.</summary>
    public Action Close { get; set; } = () => { };

    /// <summary>Something in the window, for a question that opens on top of it. Set by it.</summary>
    public Func<System.Windows.DependencyObject?> Inside { get; set; } = () => null;

    /// <summary>The window has closed.</summary>
    public virtual void Closed()
    {
    }

    private CardButton Ready(CardButton button) => button.Run is null ? button : button with
    {
        Command = new RelayCommand(() =>
        {
            if (!button.Stays) Close();
            button.Run();
        }),
    };
}

/// <summary>The cards of the design's folder "updates", with the words of the real app.</summary>
internal static class UpdateCards
{
    /// <summary>03: after a new version was installed.</summary>
    public static CardViewModel WhatsNew(string version, IReadOnlyList<News> news, Action? seen) => new($"You’re on version {version}", "Your words and settings are all here.")
    {
        Rows = [.. news.Select(n => new CardRow(n.Title, n.Help))], Main = new("OK", seen),
    };

    /// <summary>The first row of every <see cref="WhatsNew"/>, as in the design.</summary>
    public static News FreeUp { get; } = new("Free up space", "Remove parts you don’t use, in Updates");

    /// <summary>04: a better model than the one that is used.</summary>
    public static CardViewModel BetterModel(string title, string size, Action? later, Action? get) => new(title, $"{size}. The one you have keeps working until the new one passes its test.")
    {
        Second = new("Later", later), Main = new("Download", get),
    };

    /// <summary>06: the user has asked, and there was no answer.</summary>
    public static CardViewModel NoAnswer(Action? again) => new("Couldn’t check for updates", "There’s no internet, or the update site isn’t answering. Your version still works, and it’ll try again by itself.")
    {
        Second = new("Close", again is null ? null : () => { }), Main = new("Try again", again),
    };

    /// <summary>07: the new version didn't start.</summary>
    /// <param name="reportName">In the app a report is saved, and never sent.</param>
    public static CardViewModel WentBack(string version, string bad, string reportName, Action? report, Action? seen) =>
        new($"Back on version {version}", $"Version {bad} didn’t start properly, so the last one was put back. Your words and settings are safe.")
        {
            Second = new(reportName, report), Main = new("OK", seen),
        };

    /// <summary>A version has been ready for three days. The bar has said so when it was new; this comes also when the bar is hidden.</summary>
    /// <param name="byItself">It is installed at the next start. Else only when the user wants it.</param>
    public static CardViewModel Restart(string version, Action restart, bool byItself = true) => new($"Version {version} is ready", $"It has waited for three days. {(byItself ? "It installs the next time you start, or now." : "It installs when you restart it here.")} That takes a moment.")
    {
        Second = new("Later", () => { }), Main = new("Restart now", restart),
    };

    /// <summary>12: the user wants to remove the app.</summary>
    public static CardViewModel Remove(Action<bool> remove)
    {
        CardViewModel card = null!;
        return card = new($"Remove {AppInfo.Name}?", "The app and what it has downloaded are deleted from this PC. Models that you have copied there by hand stay.")
        {
            Tick = KeepWords, Second = new("Cancel", () => { }), Main = new("Remove", () => remove(card.IsTicked)),
        };
    }

    private const string KeepWords = "Keep my words and settings for next time";

    // ---- As in the design, for the pictures and the tests ----------------------------------------------------

    public static CardViewModel PretendNews() => WhatsNew("1.3", [FreeUp, new("Better at Indian names", "Speech recognition was updated"), new("Fixed: typing in Word", "It no longer skips the first letter")], null);

    public static CardViewModel PretendModel() => BetterModel("Better speech recognition is ready", "482 MB", null, null);

    public static CardViewModel PretendNoAnswer() => NoAnswer(null);

    public static CardViewModel PretendFreeUp() => new("Free up space", "Remove a part you don’t use. You can add it back later.")
    {
        Width = 520, Main = new("Done", null),
        Rows =
        [
            new("Longer requests", "4.2 GB", new("Remove", null)), new("Old speech model", "661 MB. Kept in case the new one has problems", new("Remove", null)),
            new("Activity and recordings", "38 MB", new("Delete", null)), new("Talking and typing", "661 MB", Note: "Needed"),
        ],
    };

    public static CardViewModel PretendRemove() => new($"Remove {AppInfo.SpokenName}?", "The app, its models and its recordings are deleted from this PC.")
    {
        Tick = KeepWords, Second = new("Cancel", null), Main = new("Remove", null),
    };

    public static CardViewModel PretendWentBack() => WentBack("1.2", "1.3", "Send a report", null, null);
}
