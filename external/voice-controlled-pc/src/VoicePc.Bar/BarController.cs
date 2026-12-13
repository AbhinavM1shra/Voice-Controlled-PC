using System.Windows.Threading;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;

namespace VoicePc.Bar;

/// <summary>
/// Runs on the bar's UI thread and joins the pieces there: events go into the <see cref="FeedbackModel"/>;
/// its state is drawn by the bar and the drop-down panel; its cues become earcons and screen-reader
/// announcements; the bar's buttons become the host's callbacks (<see cref="FeedbackBarOptions"/>).
/// </summary>
internal sealed class BarController
{
    private readonly FeedbackBarOptions options;
    private readonly Dispatcher dispatcher;
    private readonly FeedbackModel model;
    private readonly IBarView bar;
    private readonly PanelWindow panel;
    private readonly Earcons? earcons;
    private readonly DispatcherTimer timer;
    private Theme theme;
    private bool historyOpen;
    private Panel shown = Panel.None;
    private RecognitionMode helpMode;
    private string historyKey = "";
    private bool closing;

    private enum Panel
    {
        None,
        Help,
        History,
    }

    public BarController(FeedbackBarOptions options, Dispatcher dispatcher)
    {
        this.options = options;
        this.dispatcher = dispatcher;
        model = new FeedbackModel(new FeedbackOptions
        {
            TalkKeyName = options.TalkKeyName ?? "the talk key",
            PushToTalk = options.TalkKeyName is not null,
            Preview = options.Preview,
        }, options.StartMode, options.FollowsFocus);
        theme = Theme.Detect();
        var features = new BarFeatures(
            Microphone: options.Activation is not null,
            Mode: options.OnModeRequested is not null,
            Stop: options.OnStop is not null,
            Help: options.Help is not null,
            Answer: options.OnAnswer is not null);
        var barActions = new BarActions(
            Microphone: OnMicrophone,
            Mode: OnMode,
            Stop: OnStop,
            Help: OnHelp,
            History: OnHistory,
            Dock: OnDock,
            Close: Close,
            Answer: OnAnswer);
        bar = options.Look == BarLook.Island
            ? new IslandWindow(theme, features, barActions)
            : new BarWindow(theme, options.Float, features, barActions);
        bar.ThemeChanged += OnThemeChanged;
        panel = new PanelWindow(theme, () => { model.HideHelp(); historyOpen = false; Render(); });
        earcons = options.Earcons ? new Earcons() : null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
        {
            if (model.Tick(MonoClock.Now))
            {
                Render();
            }
        }, dispatcher);
    }

    public void Show()
    {
        bar.Show();
        Render();
        timer.Start();
    }

    /// <summary>Takes in one event (UI thread).</summary>
    public void Apply(SpeechEvent e)
    {
        if (closing)
        {
            return;
        }
        foreach (var cue in model.Apply(e, MonoClock.Now))
        {
            Give(cue);
        }
        Render();
    }

    /// <summary>An unexpected exception on the UI thread: say so in the bar rather than vanish.</summary>
    public void ReportCrash(Exception ex) =>
        Apply(new UserNotice(MonoClock.Now, NoticeKind.Error, $"Something went wrong in the bar: {ex.Message}") { Duration = TimeSpan.FromMinutes(1) });

    /// <summary>Closes both windows (the app bar gives its strip back) and ends the UI thread (UI thread).</summary>
    public void Close()
    {
        if (closing)
        {
            return;
        }
        closing = true;
        timer.Stop();
        panel.Close();
        bar.Close();
        earcons?.Dispose();
        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
    }

    private void Give(FeedbackCue cue)
    {
        if (cue.Earcon != Earcon.None && earcons is not null)
        {
            var activation = options.Activation;
            if (activation is null)
            {
                earcons.Play(cue.Earcon);
            }
            else if (!model.Hearing && !activation.TalkKeyHeld)
            {
                // Half-duplex (architecture doc, Layer 1 "Echo"): do not transcribe our own chime.
                TimeSpan length = earcons.Play(cue.Earcon);
                if (length > TimeSpan.Zero)
                {
                    activation.BeginPlayback();
                    _ = Task.Delay(length + TimeSpan.FromMilliseconds(120)).ContinueWith(_ => activation.EndPlayback(), TaskScheduler.Default);
                }
            }
        }
        if (cue.Announcement is { } text && options.Announce)
        {
            bar.Announce(text, cue.Important);
        }
    }

    private void Render()
    {
        if (closing)
        {
            return;
        }
        var state = model.Snapshot(MonoClock.Now);
        bar.Render(state);
        bar.SetHistoryOpen(historyOpen && !state.HelpVisible);
        var want = state.HelpVisible && options.Help is not null ? Panel.Help : historyOpen ? Panel.History : Panel.None;
        switch (want)
        {
            case Panel.Help when shown != Panel.Help || helpMode != state.Mode:
                IReadOnlyList<HelpSection> sections;
                try
                {
                    sections = options.Help!(state.Mode);
                }
                catch (Exception ex)
                {
                    sections = [new HelpSection("Help is not available", [new HelpItem(ex.Message)])];
                }
                panel.ShowHelp(sections, state.ModeLabel);
                helpMode = state.Mode;
                break;
            case Panel.History:
                string key = $"{state.History.Count}|{state.History.FirstOrDefault()?.UtteranceId}|{state.History.FirstOrDefault()?.Outcome}";
                if (shown != Panel.History || key != historyKey)
                {
                    var wallNow = DateTime.Now;
                    var monoNow = MonoClock.Now;
                    panel.ShowHistory(state.History, at => wallNow - (monoNow - at));
                    historyKey = key;
                }
                break;
            case Panel.None when shown != Panel.None:
                panel.Hide();
                break;
        }
        if (want != Panel.None)
        {
            panel.PlaceUnder(bar.PanelAnchor, bar.CentrePanels);
        }
        shown = want;
    }

    // ---- The bar's buttons ----

    private void OnMicrophone()
    {
        if (model.Mode == RecognitionMode.Sleep && options.OnModeRequested is { } requestMode)
        {
            Callback(() => requestMode(ControlAction.Wake), "Waking up");
        }
        else
        {
            options.Activation?.ToggleHandsFree();
        }
    }

    private void OnMode()
    {
        if (options.OnModeRequested is not { } requestMode)
        {
            return;
        }
        var action = model.Mode switch
        {
            RecognitionMode.Sleep => ControlAction.Wake,
            RecognitionMode.Spelling => ControlAction.AutoMode,
            _ when model.Policy == ModePolicy.Auto => ControlAction.CommandMode,
            RecognitionMode.Command => ControlAction.DictationMode,
            _ => ControlAction.AutoMode,
        };
        Callback(() => requestMode(action), "Changing the mode");
    }

    private void OnStop()
    {
        if (options.OnStop is { } stop)
        {
            Callback(stop, "Stop");
        }
    }

    /// <summary>The island's Yes or No on a question: the host's answer path, and the question comes down now.</summary>
    private void OnAnswer(bool yes)
    {
        if (options.OnAnswer is not { } answer || !model.DismissQuestion())
        {
            return; // nothing is asking any more (it timed out between the click and now)
        }
        Render();
        Callback(() => answer(yes), yes ? "Yes" : "No");
    }

    private void OnHelp()
    {
        model.ToggleHelp();
        historyOpen = false;
        Render();
    }

    private void OnHistory()
    {
        historyOpen = !historyOpen;
        if (historyOpen)
        {
            model.HideHelp();
        }
        Render();
    }

    private void OnDock()
    {
        bar.SetDocked(!bar.Docked);
        Render();
    }

    private void OnThemeChanged()
    {
        theme = Theme.Detect();
        bar.ApplyTheme(theme);
        panel.ApplyTheme(theme);
        shown = Panel.None; // rebuild the panel's content with the new colours
        Render();
    }

    /// <summary>
    /// Calls the host off the UI thread, so a slow handler never freezes the bar; a failure is shown in
    /// the bar.
    /// </summary>
    private void Callback(Action action, string what) => _ = Task.Run(() =>
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            dispatcher.InvokeAsync(() => Apply(new UserNotice(MonoClock.Now, NoticeKind.Error, $"{what} failed: {ex.Message}")));
        }
    });
}
