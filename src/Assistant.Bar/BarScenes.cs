using System.Windows;
using System.Windows.Controls;
using VoicePc.Feedback;

namespace Assistant.Bar;

/// <summary>What is on the user's screen at one moment of the design, for the pictures and the tests: the bar, its cards and what is drawn over other apps.</summary>
public static class BarScenes
{
    private static readonly TimeSpan T0 = TimeSpan.Zero, Ten = TimeSpan.FromSeconds(10);

    // ---- The sheets ------------------------------------------------------------------------------------------------

    /// <summary>The design's order, two in a row. The five about Windows' permission messages are a later stage: their places stay empty.</summary>
    private static readonly string?[] Places =
    [
        "Starting", "Ready", "Pointer over it", "Listening", "Hands-free", "Dictating", "Smiled", "Asleep", "Working", "Doing steps", "Waiting for yes", "Say yes", "Thumb too early", "Which one",
        "App question", "Numbers on", "Done", "Typed", "Word fixed", "Volume", "Pointing", "Gestures waiting", "Two people", "Camera off", "Not heard", "Not typed", "Cancelled", "Failed", "Window changed",
        "Blocked window", "Short commands only", "Muted in Windows", "No sound", "Checking", "Microphone changed", "Already open", "Paused", null, null, null, null, null, "Downloading", "Not installed",
        "Update ready", "Updating", "Notice", "No microphone",
    ];

    /// <summary>controls/11-status-bar: every state, and where it is.</summary>
    public static IEnumerable<(double Left, double Top, FrameworkElement Bar)> States(string appName) =>
        Places.Select((name, i) => (name, i)).Where(p => p.name is not null).Select(p => (32.0 + p.i % 2 * 584, 32.0 + p.i / 2 * 88, (FrameworkElement)Bar(p.name!, appName)));

    /// <summary>controls/13-confirmation-card: every kind of question.</summary>
    public static IEnumerable<(double Left, double Top, FrameworkElement Card)> Questions()
    {
        var unclear = Send with { WasUnclear = true };
        yield return (32, 32, Question(Send));
        yield return (456, 32, Question(ThreeSteps));
        yield return (32, 350, Question(unclear));
        yield return (456, 350, Question(DidYouMean));
        yield return (32, 677, Question(DoOrType));
        var vain = new QuestionCard();
        vain.Show(BarCards.InVain("Send"), hasTime: false);
        yield return (456, 677, vain);
    }

    // ---- The screens -----------------------------------------------------------------------------------------------

    public static BarView Bar(string state, string appName) => Bar(BarExamples.Of(state, appName), state == "Pointer over it");

    private static BarView Bar(BarLook look, bool over = false)
    {
        var view = new BarView();
        view.Show(look);
        view.ShowTools(over, canHelp: true);
        return view;
    }

    private static BarLook Asking(string heard) => new("Waiting for your yes", $"Heard “{heard}”", BarSign.Info);

    /// <summary>The screens that are built, by their names in the design.</summary>
    public static bool Has(string screen) => Screens.ContainsKey(screen);

    /// <summary>The parts of one screen and their places.</summary>
    public static IReadOnlyList<(double Left, double Top, FrameworkElement Part)> Of(string screen, string appName) => Screens[screen](appName);

    private static List<(double, double, FrameworkElement)> On(FrameworkElement bar, params (double, double, FrameworkElement)[] others) => [.. others, (440, 12, bar)];

    private static Dictionary<string, Func<string, List<(double, double, FrameworkElement)>>> Screens { get; } = new()
    {
        ["commands/01-ready"] = app => On(Bar("Ready", app)),
        ["commands/02-listening"] = app => On(Bar("Listening", app)),
        ["commands/03-working"] = app => On(Bar("Working", app)),
        ["commands/04-asking-before-it-sends"] = app => On(Bar("Waiting for yes", app), Line(760, 146, 96, 36), (912, 128, Question(Send))),
        ["commands/05-done"] = app => On(Bar("Done", app)),
        ["commands/06-pointer-over-the-bar"] = app => On(Bar("Pointer over it", app)),
        ["commands/07-what-can-i-say"] = app => On(Bar(new BarLook("Here’s what you can say", "Click the cross to close it", BarSign.Success, "Icon.CheckCircleFilled")), (480, 88, Help())),
        ["commands/08-what-it-heard"] = app => On(Bar("Pointer over it", app), (480, 88, Heard(app))),
        ["commands/09-doing-several-steps"] = app => On(Bar("Doing steps", app)),
        ["commands/10-asking-when-a-step-is-risky"] = app => On(Bar(Asking("email that I’m running late")), (520, 88, Question(ThreeSteps))),
        ["commands/11-asking-which-one"] = app => On(Bar("Which one", app), Line(380, 140, 56, 24), Line(460, 140, 56, 24)),
        ["commands/13-did-you-mean"] = app => On(Bar(Asking("bowled that")), (520, 88, Question(DidYouMean))),
        ["commands/14-the-app-asks-a-question"] = app => On(Bar("App question", app)),
        ["commands/15-change-the-volume"] = app => On(Bar("Volume", app)),
        ["commands/16-asleep"] = app => On(Bar("Asleep", app)),
        ["dictation/01-dictating"] = app => On(Bar("Dictating", app)),
        ["dictation/04-word-fixed"] = app => On(Bar("Word fixed", app)),
        ["dictation/06-do-that-or-type-it"] = app => On(Bar(Asking("start a new numbered list")), (520, 88, Question(DoOrType))),
        ["dictation/07-not-sure-so-not-typed"] = app => On(Bar("Not typed", app)),
        ["every-start/01-starts-by-itself"] = app => On(Bar("Checking", app)),
        ["every-start/02-ready-no-questions"] = app => On(Bar("Ready", app)),
        ["every-start/03-only-asks-about-what-changed"] = app => On(Bar("Microphone changed", app), (500, 88, MicrophoneGone())),
        ["every-start/05-opened-twice-by-mistake"] = app => On(Bar("Already open", app)),
        ["every-start/07-paused"] = app => On(Bar("Paused", app)),
    };

    private static Asks Send => new(T0, 1, 1, AskWhy.Risky, "Click Send", Ten) { Button = "Send", App = "Mail", Heard = "click send", NeedsVoice = true };

    private static Asks ThreeSteps => new(T0, 1, 1, AskWhy.Risky, "Click New message", Ten)
    {
        Steps = ["Click New message", "Type “Running late, start without me”", "Click Send"], App = "Mail", Heard = "email that I’m running late",
    };

    private static Asks DidYouMean => new(T0, 1, 1, AskWhy.DidYouMean, "Bold that", Ten) { Heard = "bowled that", Learns = true };

    private static Asks DoOrType => new(T0, 1, 1, AskWhy.DoOrType, "Start numbered list", Ten) { Heard = "start a new numbered list", Learns = true };

    private static QuestionCard Question(Asks asks)
    {
        var card = new QuestionCard();
        card.Show(QuestionWords.Of(asks, isOutlined: true));
        // The design's moment: 6 seconds and a bit are left.
        card.ShowTime(TimeSpan.FromSeconds(6), Ten);
        return card;
    }

    /// <summary>The blue line around a button of another app.</summary>
    private static (double, double, FrameworkElement) Line(double x, double y, double width, double height)
    {
        var line = OutlineWindow.Draw();
        (line.Width, line.Height) = (width + 2 * OutlineWindow.Around, height + 2 * OutlineWindow.Around);
        return (x - OutlineWindow.Around, y - OutlineWindow.Around, line);
    }

    private static NoteCard MicrophoneGone()
    {
        var card = new NoteCard();
        card.ShowMicrophoneGone("Headset");
        return card;
    }

    private static ListCard Help()
    {
        var card = new ListCard { Room = 780 };
        card.ShowHelp(
        [
            new("Apps and windows", [new("“Open Word”", "Works for any app on your PC"), new("“Switch to Mail”", "Goes to an app that’s open"), new("“Close window”", "Asks first")]),
            new("On the screen", [new("“Click Save”", "Clicks a button by its name"), new("“Show numbers”", "Numbers every button"), new("“Click this”", "Clicks what you’re pointing at")]),
            new("While you write", [new("“New line”", "Starts a new line"), new("“Bold that”", "Makes your last words bold"), new("“Scratch that”", "Removes your last words")]),
            new("Your PC", [new("“Volume to 50”", "Also brightness, mute and dark mode"), new("“Stop”", "Stops whatever it’s doing")]),
        ]);
        return card;
    }

    private static ListCard Heard(string appName)
    {
        var card = new ListCard { Room = 780 };
        card.ShowHeard(
        [
            new(5, "Set the volume to 50", "", "Volume is 50%", HeardKind.Done), new(4, "Click send", "yes", "Clicked Send in Mail", HeardKind.Done),
            new(3, "Click cent", "", "Didn’t catch that. Nothing was done", HeardKind.NotCaught), new(2, "Open Word", "", "Opened Word", HeardKind.Done),
            new(1, "Close window", "no", "Cancelled", HeardKind.Stopped),
        ], appName);
        return card;
    }
}
