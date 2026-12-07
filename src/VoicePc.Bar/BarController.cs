using System.Threading.Channels;
using System.Windows;
using System.Windows.Threading;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Speech;

namespace VoicePc.Bar;

/// <summary>Handles "what can I say" itself (the bar shows the list); everything else goes to the inner runner.</summary>
internal sealed class UiStepRunner(IStepRunner inner) : IStepRunner
{
    public bool IsPreview => inner.IsPreview;

    public Task<StepResult> RunAsync(CommandStep step, CancellationToken cancel) => step.Route switch
    {
        CommandRoute { Match.Id: "help.what_can_i_say" } => Task.FromResult(StepResult.Success("Showing what you can say")),
        _ => inner.RunAsync(step, cancel),
    };
}

/// <summary>
/// Joins the pieces on the UI thread: the pipeline's events and the plan runner's events go into the
/// <see cref="FeedbackModel"/>; the model's state is drawn by the bar and the drop-down panel; its cues
/// become earcons and screen-reader announcements; the bar's buttons become requests to Layers 2 and 4.
/// </summary>
internal sealed class BarController
{
    private readonly BarOptions options;
    private readonly Application app;
    private readonly Dispatcher dispatcher;
    private readonly FeedbackModel model;
    private readonly BarWindow bar;
    private readonly PanelWindow panel;
    private readonly Earcons? earcons;
    private readonly DispatcherTimer timer;
    private readonly string talkKey;
    private Theme theme;
    private VoiceSession? session;
    private PlanRunner? plans;
    private PhraseGrammar? helpGrammar;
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

    public BarController(BarOptions options, Application app)
    {
        this.options = options;
        this.app = app;
        dispatcher = app.Dispatcher;
        talkKey = VoiceSession.TalkKeyName(options.Listen);
        bool replay = options.Listen.WavPath is not null;
        model = new FeedbackModel(new FeedbackOptions
        {
            TalkKeyName = talkKey,
            PushToTalk = !replay,
            Preview = true, // until Layers 5, 7 and 8 exist
        }, options.Listen.Mode, followsFocus: options.Listen.FollowFocus && !replay);
        theme = Theme.Detect();
        bar = new BarWindow(theme, options.Float, new BarActions(
            Microphone: OnMicrophone,
            Mode: OnMode,
            Stop: OnStop,
            Help: OnHelp,
            History: OnHistory,
            Dock: OnDock,
            Close: () => _ = CloseAsync()));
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
        _ = StartAsync();
    }

    /// <summary>An unexpected exception on the UI thread: say so in the bar rather than vanish.</summary>
    public void ReportCrash(Exception ex) =>
        Apply(new UserNotice(MonoClock.Now, NoticeKind.Error, $"Something went wrong: {ex.Message}") { Duration = TimeSpan.FromMinutes(1) });

    private async Task StartAsync()
    {
        Apply(new UserNotice(MonoClock.Now, NoticeKind.Info, "Loading speech models…") { Duration = TimeSpan.FromMinutes(2) });
        try
        {
            session = await Task.Run(() => VoiceSession.Create(options.Listen, Post));
        }
        catch (Exception ex)
        {
            // Shown as a problem: the bar says "Voice control stopped" and the hint line gives the reason.
            Apply(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Stopped, null, null, ex.Message)));
            return;
        }
        if (closing)
        {
            await session.DisposeAsync();
            return;
        }
        helpGrammar = session.Grammar;
        var runner = new UiStepRunner(new PreviewStepRunner(options.PreviewStep));
        var started = session;
        plans = new PlanRunner(runner, describe: route => CommandText.Title(route, started.AppDisplayName), trace: started.Trace);
        plans.Start();
        _ = Task.Run(() => PumpAsync(session.Events, toPlans: true));
        _ = Task.Run(() => PumpAsync(plans.Events, toPlans: false));
        try
        {
            session.Start();
        }
        catch (Exception ex)
        {
            Apply(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Stopped, null, null, $"Could not start listening: {ex.Message}")));
            return;
        }
        Apply(new UserNotice(MonoClock.Now, NoticeKind.Info, session.Replay
            ? "Replaying the recording…"
            : $"Ready. Hold {talkKey} and speak, or double-tap it for hands-free.") { Duration = TimeSpan.FromSeconds(6) });
        if (session.Replay)
        {
            _ = session.Completion.ContinueWith(_ => Post(new UserNotice(MonoClock.Now, NoticeKind.Info, "The recording has finished.")
            {
                Duration = TimeSpan.FromMinutes(10),
            }), TaskScheduler.Default);
        }
    }

    private async Task PumpAsync(ChannelReader<SpeechEvent> events, bool toPlans)
    {
        try
        {
            await foreach (var e in events.ReadAllAsync().ConfigureAwait(false))
            {
                if (toPlans)
                {
                    plans?.Observe(e);
                }
                if (e is not UtteranceAudio) // audio chunks are for the recogniser, not the bar
                {
                    Post(e);
                }
            }
        }
        catch (Exception ex)
        {
            Post(new UserNotice(MonoClock.Now, NoticeKind.Error, $"Voice control stopped: {ex.Message}"));
        }
    }

    /// <summary>From any thread.</summary>
    private void Post(SpeechEvent e) => dispatcher.InvokeAsync(() => Apply(e), DispatcherPriority.Normal);

    private void Apply(SpeechEvent e)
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

    private void Give(FeedbackCue cue)
    {
        if (cue.Earcon != Earcon.None && earcons is not null)
        {
            var activation = session?.Activation;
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
        var want = state.HelpVisible ? Panel.Help : historyOpen ? Panel.History : Panel.None;
        switch (want)
        {
            case Panel.Help when shown != Panel.Help || helpMode != state.Mode:
                helpGrammar ??= BuiltInPhrases.CreateGrammar();
                panel.ShowHelp(HelpContent.For(helpGrammar, state.Mode, talkKey, pushToTalk: session is not { Replay: true }), state.ModeLabel);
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
            panel.PlaceUnder(bar);
        }
        shown = want;
    }

    // ---- The bar's buttons ----

    private void OnMicrophone()
    {
        if (session?.Routing is { } routing)
        {
            routing.Request(model.Mode == RecognitionMode.Sleep ? ControlAction.Wake
                : model.HandsFree ? ControlAction.StopListening : ControlAction.StartListening);
        }
        else
        {
            session?.Activation.ToggleHandsFree();
        }
    }

    private void OnMode()
    {
        if (session?.Routing is not { } routing)
        {
            return;
        }
        routing.Request(model.Mode switch
        {
            RecognitionMode.Sleep => ControlAction.Wake,
            RecognitionMode.Spelling => ControlAction.AutoMode,
            _ when model.Policy == ModePolicy.Auto => ControlAction.CommandMode,
            RecognitionMode.Command => ControlAction.DictationMode,
            _ => ControlAction.AutoMode,
        });
    }

    private void OnStop()
    {
        if (session?.Routing is { } routing)
        {
            routing.RequestStop(); // cancels the utterance in progress; its Stop route also stops the plan runner
        }
        else
        {
            session?.Activation.CancelUtterance();
            plans?.Stop();
        }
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

    private async Task CloseAsync()
    {
        if (closing)
        {
            return;
        }
        closing = true;
        timer.Stop();
        panel.Hide();
        bar.SetDocked(false); // give the reserved strip back at once
        bar.Hide();
        try
        {
            if (session is not null)
            {
                await session.DisposeAsync();
            }
            if (plans is not null)
            {
                await plans.DisposeAsync();
            }
        }
        catch (Exception)
        {
            // Shutting down: nothing useful to report.
        }
        earcons?.Dispose();
        panel.Close();
        bar.Close();
        app.Shutdown();
    }
}
