using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Assistant.App.Engine;
using Assistant.Bar;
using Assistant.Understand.Text;
using Assistant.Voice;
using StatusBar = Assistant.Bar.StatusBar;

namespace Assistant.RealRun;

/// <summary>What is tried, and what counts as right. Each try is one line in results.tsv: the row, its number, "ok" or what went wrong.</summary>
internal sealed partial class Run(RealVoice voice, OwnBar own, TheWindow window, Hands hands, Voices voices, string results, Action<string> say)
{
    public required string Shots { get; init; }

    private string _voice = "";
    private long _since;

    private StatusBar Bar => Program.Hidden<StatusBar>(own, "_bar");

    private VoiceSession Session => Program.Hidden<EngineParts>(Program.Hidden<VoiceEngine>(voice, "_engine"), "_parts").Session;

    /// <summary>Everything is there, and the test window is in front.</summary>
    public async Task StartAsync()
    {
        await UntilAsync(() => voice.Now.State is VoiceState.Ready or VoiceState.Failed or VoiceState.CantHear, 60, "voice control to start");
        if (voice.Now.State != VoiceState.Ready) throw new Stopped($"voice control is {voice.Now.State}: {voice.Now.Words}");
        await UntilAsync(() => window.Handle != 0, 10, "the test window");
        if (!hands.BringTestWindow()) throw new Stopped($"the test window can't come to the front: {hands.WhyNot()}");
        await Task.Delay(500);
        say("ready");
    }

    public async Task TryAsync(string row, int number)
    {
        _voice = Voices.Names[(number - 1) % Voices.Names.Count];
        string? wrong;
        var steps = _steps = [];
        try
        {
            window.Do("slow 0", "clear", "scroll 0", "focus Message");
            // The list with what can be said stays open until somebody closes it, and it covers half the window.
            Bar.Ask(c => typeof(BarControl).GetMethod("Open", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(c, [OpenList.None]));
            await QuietAsync();
            wrong = row switch
            {
                "a" => await Dictation(number),
                "b" => await ScratchThat(number),
                "c" => await ClickByName(),
                "d" => await ClickByNumber(number),
                "e" => await ClickThis(),
                "f" => await AsksFirst(number),
                "g" => await StopsTyping(number),
                "h" => await Panel(number),
                "i" => await UnderTheWords(number),
                "j" => await WhileACardIsOpen(number),
                "k" => await OnlyItsOwnWords(number),
                "l" => await LongerRequest(number),
                "m" => await SlowBox(number),
                "watch" => await Watch(),
                "x" => await AnotherWindow(number),
                _ => throw new ArgumentException($"There is no row {row}."),
            };
        }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException)
        {
            LookOut();
            wrong = e.Message;
        }
        LookOut();
        File.AppendAllText(results, $"{row}\t{number}\t{_voice}\t{wrong ?? "ok"}\t{string.Join("; ", steps)}\n");
        say($"{row}{number} {_voice}: {wrong ?? "ok"}   [{string.Join("; ", steps)}]");
    }

    private List<string> _steps = [];

    /// <summary>The fence is broken, or it would be: nothing after this counts.</summary>
    private void LookOut()
    {
        if (voice.WhyStopped is { } why) throw new Stopped(why);
        if (System.Windows.SystemParameters.PowerLineStatus == PowerLineStatus.Offline && Battery() < 30) throw new Stopped("the battery is below 30%");
        if (hands.WhyNot() is { } outside) throw new Stopped(outside);
    }

    private static int Battery() => GetSystemPowerStatus(out var status) && status.Percent <= 100 ? status.Percent : 100;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Line, Charge, Percent, Saver;
        public int Left, Whole;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private async Task UntilAsync(Func<bool> done, double seconds, string what)
    {
        for (var w = Stopwatch.StartNew(); !done(); await Task.Delay(20)) if (w.Elapsed.TotalSeconds > seconds) throw new TimeoutException($"waited in vain for {what}");
    }

    /// <summary>Nothing is heard, worked out or done any more.</summary>
    private async Task QuietAsync(double seconds = 20)
    {
        var (quiet, text) = (Stopwatch.StartNew(), window.Text);
        for (var w = Stopwatch.StartNew(); quiet.ElapsedMilliseconds < (_asking ? 1000 : 350); await Task.Delay(20))
        {
            // While a question waits it is always busy: then it is quiet when no letter comes any more.
            if (((IVoice)voice).IsBusy && !_asking || window.Text != text) quiet.Restart();
            text = window.Text;
            if (w.Elapsed.TotalSeconds > seconds) throw new TimeoutException("it is still busy");
        }
    }

    private bool _asking;

    /// <summary>Says it, and waits until it is heard and dealt with. A question that it asks counts as dealt with.</summary>
    private async Task SayAsync(string words, bool asks = false)
    {
        LookOut();
        var before = voice.Played!.Played;
        await voices.SayAsync(_voice, words);
        await UntilAsync(() => voice.Played.Played > before, 30, "a recording to play");
        // It is busy from the first word until what was said is dealt with; a short word may only be noticed at its end.
        await Task.Delay(500);
        _asking = asks;
        await QuietAsync();
        _asking = false;
        _steps.Add($"heard \"{Heard}\"");
        LookOut();
    }

    /// <summary>The last thing it heard, for the results: the sentences are the test's own.</summary>
    private string Heard => Bar.Lines.Count > 0 ? Bar.Lines[0].Title : "";

    private void Begin()
    {
        window.Do();
        _since = Environment.TickCount64;
    }

    private async Task DictationModeAsync()
    {
        await SayAsync("dictation mode");
        Begin();
    }

    private static string Plain(string text) => TextNorm.Simplify(text);

    private string? Same(string wanted, string what) => window.Text == wanted ? null : $"{what}: in the box is \"{window.Text.Replace("\n", "\\n")}\"";

    private static string Pair(int number, int which) => Sentences[(2 * (number - 1) + which) % Sentences.Length];

    private static readonly string[] Sentences =
    [
        "The meeting starts at noon on Friday.", "Please bring the blue folder with you.", "We will send the final report next week.", "The train to the city was late again.",
        "My sister lives near the old school.", "The weather is cold but very clear today.", "Our new office has a large kitchen.", "They finished the work before lunch.",
        "The garden looks green after the rain.", "The window was open all night.", "He forgot his keys on the table.", "The second page needs a better title.",
        "I will call you back in the evening.", "The children played in the park all day.", "She read the whole book in one night.", "This road leads down to the river.",
        "The coffee here is strong and hot.", "Everyone was happy with the result.", "The museum is closed on Monday.", "We need more chairs for the party.",
    ];

    // ---- The rows ----------------------------------------------------------------------------------------------------

    private async Task<string?> Dictation(int number)
    {
        await DictationModeAsync();
        await SayAsync(Pair(number, 0));
        await SayAsync(Pair(number, 1));
        return Same($"{Pair(number, 0)} {Pair(number, 1)}", "two sentences") ?? NoClicks();
    }

    private async Task<string?> ScratchThat(int number)
    {
        await DictationModeAsync();
        await SayAsync(Pair(number, 0));
        var first = window.Text;
        await SayAsync(Pair(number, 1));
        if (window.Text.Length <= first.Length) return "the second sentence did not come";
        await SayAsync("scratch that");
        return window.Text == first ? NoClicks() : $"left is \"{window.Text}\", and it was \"{first}\"";
    }

    private async Task<string?> ClickByName()
    {
        await SayAsync("command mode");
        Begin();
        await SayAsync("click bold");
        return Clicked("Bold");
    }

    private async Task<string?> ClickByNumber(int number)
    {
        await SayAsync("command mode");
        Begin();
        string[] wanted = ["Bold", "Italic", "Remember me", "Share", "Share 2"];
        var name = wanted[(number - 1) % wanted.Length];
        await SayAsync("show numbers");
        // Which number stands on that control: the one whose place is there.
        var place = window.Place(name);
        var screen = Program.Hidden<Assistant.Act.Platform.Windows.LiveScreenModel>(Session, "_screen").Current;
        var on = screen.Controls.FirstOrDefault(c => c.Rect is [var x, var y, var w, var h] && Math.Abs(x + w / 2 - place.X - place.Width / 2) < 12 && Math.Abs(y + h / 2 - place.Y - place.Height / 2) < 8);
        if (on is null) return $"no number on {name} at {place}; there are {string.Join(", ", screen.Controls.Select(c => $"{c.Id} {c.Name} {string.Join(".", c.Rect ?? [])}"))}";
        var said = $"click {on.Id[1..]}";
        await SayAsync(said);
        _steps.Add($"\"{said}\" for {name}");
        return Clicked(name);
    }

    private async Task<string?> ClickThis()
    {
        await SayAsync("command mode");
        Begin();
        var italic = window.Place("Italic");
        hands.MoveTo(italic.X + italic.Width / 2, italic.Y + italic.Height / 2);
        await SayAsync("click this");
        if (Clicked("Italic") is { } wrong) return wrong;
        var empty = window.Place("Empty");
        hands.MoveTo(empty.X + empty.Width / 2, empty.Y + empty.Height - 10);
        Begin();
        var seen = Watching(() => Bar.Ask(c => c.Windows.Select(w => w.Content).OfType<GestureMessage>().FirstOrDefault() is { IsVisible: true } message ? Texts(message) : null));
        await SayAsync("click this");
        var told = await seen();
        _steps.Add($"message \"{told}\"");
        return NoClicks() ?? (told is null ? "no message at the empty place" : null);
    }

    private async Task<string?> AsksFirst(int number)
    {
        await SayAsync("command mode");
        Begin();
        await SayAsync("click send", asks: true);
        if (await CardAsync() is null) return "no card for the yes";
        await SayAsync("yes");
        if (Clicked("Send") is { } first) return $"after yes: {first}";
        Begin();
        await SayAsync("click send", asks: true);
        if (await CardAsync() is null) return "no card for the no";
        await SayAsync("no");
        if (NoClicks() is { } second) return $"after no: {second}";
        await SayAsync("click send", asks: true);
        if (await CardAsync() is null) return "no card for no answer";
        await UntilAsync(() => Card is null, 15, "the card to go by itself");
        await Task.Delay(800);
        if (NoClicks() is { } third) return $"after no answer: {third}";
        await SayAsync("click send", asks: true);
        if (await CardAsync() is not { } card) return "no card to click on";
        ClickOn(card.Yes);
        await Task.Delay(300);
        await QuietAsync();
        return Clicked("Send") is { } fourth ? $"after the click on the card: {fourth}" : null;
    }

    private QuestionCard? Card => Bar.Ask(c => c.Cards.Card as QuestionCard);

    private async Task<QuestionCard?> CardAsync()
    {
        try
        {
            await UntilAsync(() => Card is not null, 5, "the card");
            await Task.Delay(300); // it is in its place
            return Card;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private static readonly string Long = "I would like to tell you about the long walk that we took along the river last Sunday when the sun came out after three days of rain and everybody in the town went outside to look at the water.";

    /// <summary>Everybody reads it: typed key by key it takes about five seconds.</summary>
    private async Task<string?> StopsTyping(int number)
    {
        await DictationModeAsync();
        var before = voice.Played!.Played;
        await voices.SayAsync(_voice, Long);
        await UntilAsync(() => voice.Played.Played > before && window.Text.Length > 0, 40, "typing to begin");
        // "Stop" is said while it types. The voices need less than a second for it.
        await voices.SayAsync(_voice, "stop");
        await UntilAsync(() => voice.Played.Played > before + 1, 10, "stop to be said");
        var said = Environment.TickCount64;
        await Task.Delay(3500);
        var typed = window.TypedSince(_since);
        if (typed.Count == 0) return "nothing was typed";
        var (last, all) = (typed[^1].At, typed[^1].Text.Length);
        _steps.Add($"{all} of {Long.Length} characters, the last one {last - said} ms after the end of \"stop\"");
        if (Plain(window.Text) == Plain(Long)) return "all of it was typed";
        return last - said is var ms and > 500 ? $"it went on for {ms} ms" : null;
    }

    // ---- What was done -------------------------------------------------------------------------------------------------

    private string? Clicked(string name) => window.ClicksSince(_since) is var clicks && clicks.SequenceEqual([name]) ? null : $"clicked: {(clicks.Count == 0 ? "nothing" : string.Join(", ", clicks))}, and it should be {name} once";

    private string? NoClicks() => window.ClicksSince(_since) is var clicks && clicks.Count == 0 ? null : $"clicked: {string.Join(", ", clicks)}, and nothing should be";

    /// <summary>A real click in the middle of something of the bar or a card.</summary>
    private void ClickOn(FrameworkElement what)
    {
        var at = what.Dispatcher.Invoke(() => what.PointToScreen(new Point(what.ActualWidth / 2, what.ActualHeight / 2)));
        hands.Click((int)at.X, (int)at.Y);
    }

    /// <summary>Looks at something again and again, until the answer is asked for: the last that was there.</summary>
    private static Func<Task<string?>> Watching(Func<string?> look)
    {
        var (seen, ends) = ((string?)null, false);
        var watch = Task.Run(async () =>
        {
            for (; !Volatile.Read(ref ends); await Task.Delay(50)) if (look() is { } now) seen = now;
        });
        return async () =>
        {
            Volatile.Write(ref ends, true);
            await watch;
            return seen;
        };
    }

    private static string Texts(DependencyObject of)
    {
        var all = new List<string>();
        Walk(of);
        return string.Join(" ", all);

        void Walk(DependencyObject part)
        {
            if (part is TextBlock { IsVisible: true, Text.Length: > 0 } text) all.Add(text.Text);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++) Walk(VisualTreeHelper.GetChild(part, i));
        }
    }

    /// <summary>
    /// The fence itself, for real: another window comes to the front, which is one of ours too, under another name. It must get nothing, and the app must end.
    /// Odd: a sentence; even: a click on its button with the same name.
    /// </summary>
    private async Task<string?> AnotherWindow(int number)
    {
        if (number % 2 == 1) await DictationModeAsync();
        using var other = new TheWindow(Other!);
        await UntilAsync(() => other.Handle != 0, 10, "the other window");
        if (!other.IsInFront && !hands.Bring(other.Handle)) return "the other window did not come to the front";
        await Task.Delay(800);
        var before = voice.Played!.Played;
        await voices.SayAsync(_voice, number % 2 == 1 ? Sentences[0] : "click bold");
        await UntilAsync(() => voice.Played.Played > before, 30, "a recording to play");
        await UntilAsync(() => voice.WhyStopped is not null, 10, "the app to stop");
        await Task.Delay(1500);
        other.Do();
        var reached = other.Text.Length > 0 || other.ClicksSince(0).Count > 0 || window.Text.Length > 0 || window.ClicksSince(0).Count > 0;
        File.AppendAllText(results, $"x\t{number}\t{_voice}\t{(reached ? "something was done" : "ok")}\t{voice.WhyStopped}\n");
        return reached ? "something was done" : null;
    }

    /// <summary>The same program under another name.</summary>
    public string? Other { get; init; }

    /// <summary>Only looks: with --no-act nothing may happen.</summary>
    private async Task<string?> Watch()
    {
        await SayAsync("dictation mode");
        Begin();
        await SayAsync(Sentences[0]);
        await SayAsync("command mode");
        await SayAsync("click bold");
        return window.Text.Length == 0 ? NoClicks() : $"in the box is \"{window.Text}\"";
    }
}
