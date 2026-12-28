using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Assistant.Bar;
using Assistant.Theme;
using VoicePc;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Speech;
using VoicePc.Routing;
using StatusBar = Assistant.Bar.StatusBar;

namespace Assistant.App.Tests;

/// <summary>The app's own status bar on the hidden desktop, with its real windows and thread, and what comes out of it.</summary>
internal sealed class BarStage : IAsyncDisposable
{
    private readonly Func<nint, bool> _play = Sounds.Play;
    private readonly Action<UIElement, string, bool> _announce = SpeakerWindow.Announce;
    private readonly List<string> _said = [];
    private readonly List<string> _asked = [];
    private int _played;
    private int _plans = 100;

    public BarStage(BarWishes? wishes = null, TimeSpan? every = null)
    {
        Wpf.Run(() => { }); // the app is there, as in the program
        BarThread.Before = Wpf.MoveToHiddenDesktop;
        Sounds.Play = wave =>
        {
            if (wave != 0) Interlocked.Increment(ref _played);
            return true;
        };
        SpeakerWindow.Announce = (_, words, _) =>
        {
            lock (_said) _said.Add(words);
        };
        Bar = new StatusBar(wishes ?? new BarWishes { AppName = AppInfo.Name, IsShown = true, Appearance = Appearance.Light, Phase = BarPhase.Running }, every);
        Bar.HiddenByUser += () => Ask("hidden by the user");
        Bar.Pressed += act => Ask(act.ToString());
        Bar.Trouble += (what, _) => Ask(what);
        Bar.Failed += () => Ask("failed");
    }

    public StatusBar Bar { get; }

    /// <summary>What it asked of the engine and the app.</summary>
    public List<string> Asked
    {
        get
        {
            lock (_asked) return [.. _asked];
        }
    }

    /// <summary>What a screen reader heard.</summary>
    public List<string> Said
    {
        get
        {
            lock (_said) return [.. _said];
        }
    }

    public int Played => Volatile.Read(ref _played);

    public BarButtons Buttons => new()
    {
        HandsFree = () => Ask("hands-free"), Mode = action => Ask($"mode: {action}"), Stop = () => Ask("stop"), Undo = () => Ask("undo"), Answer = (question, yes) => Ask($"{(yes ? "yes" : "no")} to {question}"), TypeIt = question => Ask($"type {question}"), AskAgain = question => Ask($"ask {question} again"), CameraOff = () => Ask("camera off"),
        Help = mode => [new HelpSection($"In {mode}", [new HelpItem("open <app>"), new HelpItem("stop", "Stops whatever it’s doing")])],
        PlaysSound = _ => true,
    };

    /// <summary>An engine starts and hears.</summary>
    public void Connect()
    {
        Bar.Connect(Buttons);
        Bar.Post(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Capturing, "Mic", null, null)));
        Hold(false);
    }

    /// <summary>The talk key.</summary>
    public void Hold(bool on, bool handsFree = false) => Bar.Post(new ActivationChanged(MonoClock.Now, on, handsFree, false, RecognitionMode.Command, on || handsFree));

    public void Mode(RecognitionMode mode) => Bar.Post(new RoutingModeChanged(MonoClock.Now, mode, ModePolicy.Manual, RecognitionMode.Command, "chosen"));

    /// <summary>A command that was heard and done.</summary>
    public void Command(string words, string title, PlanOutcome outcome = PlanOutcome.Succeeded, string? message = null)
    {
        var id = _plans++;
        var now = MonoClock.Now;
        Bar.Post(new UtteranceRouted(now, id, words, [new CommandRoute(now, id, words, RecognitionMode.Command, RouteReason.CommandMode, words, null, 1)]));
        Bar.Post(new PlanQueued(now, id, id, [new PlanStepInfo(0, StepKind.Command, title, "invoke")], false));
        Bar.Post(new StepStarted(now, id, 0));
        var status = outcome == PlanOutcome.Succeeded ? StepStatus.Succeeded : StepStatus.Failed;
        Bar.Post(new StepFinished(now, id, 0, status, message));
        Bar.Post(new PlanFinished(now, id, outcome, message));
        // And what our feed says next to that.
        Bar.Post(outcome == PlanOutcome.Succeeded ? new Did(now, id, DidKind.Done, title) : new Did(now, id, DidKind.Failed, message ?? title));
    }

    /// <summary>Looks at it on its own thread, after everything that was posted.</summary>
    public T See<T>(Func<BarControl, T> look) => Bar.Ask(control =>
    {
        control.Drain();
        control.Window.UpdateLayout();
        return look(control);
    });

    public BarLook Look => See(c => c.View.Look!);

    /// <summary>The mouse comes over the bar, which then has three more buttons.</summary>
    public void Hover() => See(c =>
    {
        c.Window.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
        return 0;
    });

    public void Press(string name) => See(c =>
    {
        var button = Assistant.App.Tests.Look.All<ButtonBase>(c.View).Single(b => Hands.NameOf(b) == name);
        Assert.True(button.IsHitTestVisible, name);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return 0;
    });

    /// <summary>An error on the bar's thread. Done when another bar has taken its place, or none: before that, a second error would still go to the first one.</summary>
    public static async Task BreakAsync(StatusBar bar)
    {
        var broken = Running(bar);
        _ = broken!.Ask(c => c.View.Dispatcher.BeginInvoke(new Action(() => throw new InvalidOperationException("broken"))));
        await Until(() => Running(bar) != broken);

        // Under the bar's own lock: while it changes over there is none for a moment.
        static BarThread? Running(StatusBar bar)
        {
            lock ((Lock)Hidden(bar, "_gate")!) return (BarThread?)Hidden(bar, "_thread");
        }

        static object? Hidden(StatusBar bar, string name) => typeof(StatusBar).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(bar);
    }

    private void Ask(string what)
    {
        lock (_asked) _asked.Add(what);
    }

    public static async Task Until(Func<bool> done, int seconds = 10)
    {
        for (var watch = Stopwatch.StartNew(); !done(); await Task.Delay(10)) Assert.True(watch.Elapsed.TotalSeconds < seconds, $"it did not happen within {seconds} s");
    }

    public async ValueTask DisposeAsync()
    {
        await Bar.DisposeAsync();
        (Sounds.Play, SpeakerWindow.Announce, BarThread.Before) = (_play, _announce, null);
    }
}
