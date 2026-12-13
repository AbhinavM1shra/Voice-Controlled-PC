using System.Windows;
using VoicePc.Activation;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Speech;

namespace VoicePc.Bar;

/// <summary>Handles "what can I say" itself (the bar shows the list); everything else goes to the inner runner.</summary>
internal sealed class HelpStepRunner(IStepRunner inner) : IStepRunner
{
    public bool IsPreview => inner.IsPreview;

    public Task<StepResult> RunAsync(CommandStep step, CancellationToken cancel) => step.Route switch
    {
        CommandRoute { Match.Id: CommandsYaml.HelpId } => Task.FromResult(StepResult.Success("Showing what you can say")),
        _ => inner.RunAsync(step, cancel),
    };
}

/// <summary>
/// vpc-bar: opens the bar (through <see cref="FeedbackBar"/>, as any host would), then loads Layers 1–4,
/// and feeds the bar the pipeline's events and the plan runner's until the bar is closed.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        BarOptions options;
        try
        {
            options = BarOptions.Parse(args);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            MessageBox.Show($"{ex.Message}\n\n{BarOptions.Usage}", "vpc-bar", MessageBoxButton.OK, MessageBoxImage.Error);
            return 2;
        }
        if (options.Help)
        {
            MessageBox.Show(BarOptions.Usage, "vpc-bar", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        bool replay = options.Listen.WavPath is not null;
        string? talkKey = replay ? null : VoiceSession.TalkKeyName(options.Listen);
        var activation = new ActivationController();
        PhraseGrammar grammar;
        try
        {
            // Layer 4's grammar: a commands.yaml (--commands, $VOICEPC_COMMANDS, or data/commands.yaml searched upwards).
            grammar = CommandsYaml.CreateGrammar(CommandsYaml.Find(options.Listen.CommandsPath));
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
        {
            MessageBox.Show(ex.Message, "vpc-bar", MessageBoxButton.OK, MessageBoxImage.Error);
            return 3;
        }
        VoiceSession? session = null;

        await using var bar = await FeedbackBar.StartAsync(new FeedbackBarOptions
        {
            Float = options.Float,
            Look = options.ClassicBar ? BarLook.Bar : BarLook.Island,
            Earcons = options.Earcons,
            Announce = options.Announce,
            TalkKeyName = talkKey,
            StartMode = options.Listen.Mode,
            FollowsFocus = options.Listen.FollowFocus && !replay,
            Preview = true, // until Layers 5, 7 and 8 exist
            Activation = activation,
            // Stop cancels the utterance in progress; its Stop route also stops the plan runner.
            OnStop = () => session?.Routing?.RequestStop(),
            OnModeRequested = action => session?.Routing?.Request(action),
            Help = mode => HelpContent.For(grammar, mode, talkKey ?? "the talk key", pushToTalk: !replay),
        });

        bar.Post(new UserNotice(MonoClock.Now, NoticeKind.Info, "Loading speech models…") { Duration = TimeSpan.FromMinutes(2) });
        try
        {
            session = await Task.Run(() => VoiceSession.Create(options.Listen, activation, grammar, bar.Post));
        }
        catch (Exception ex)
        {
            // Shown as a problem: the bar says "Voice control stopped" and the hint line gives the reason.
            bar.Post(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Stopped, null, null, ex.Message)));
            await bar.Closed;
            return 1;
        }

        await using (session)
        {
            if (bar.Closed.IsCompleted)
            {
                return 0; // closed while the models were loading
            }
            var current = session;
            await using var plans = new PlanRunner(new HelpStepRunner(new PreviewStepRunner(options.PreviewStep)),
                describe: route => CommandText.Title(route, current.AppDisplayName), trace: current.Trace);
            plans.Start();
            _ = Task.Run(async () =>
            {
                await foreach (var e in current.Events.ReadAllAsync())
                {
                    plans.Observe(e);
                    bar.Post(e);
                }
            });
            _ = bar.PumpAsync(plans.Events);
            try
            {
                current.Start();
            }
            catch (Exception ex)
            {
                bar.Post(new CaptureStatusChanged(MonoClock.Now, new CaptureStatus(MicrophoneState.Stopped, null, null, $"Could not start listening: {ex.Message}")));
                await bar.Closed;
                return 1;
            }
            bar.Post(new UserNotice(MonoClock.Now, NoticeKind.Info, replay
                ? "Replaying the recording…"
                : $"Ready. Hold {talkKey} and speak, or double-tap it for hands-free.") { Duration = TimeSpan.FromSeconds(6) });
            if (replay)
            {
                _ = current.Completion.ContinueWith(_ => bar.Post(new UserNotice(MonoClock.Now, NoticeKind.Info, "The recording has finished.")
                {
                    Duration = TimeSpan.FromMinutes(10),
                }), TaskScheduler.Default);
            }

            await bar.Closed; // the close button: the bar has already given its strip back
            return 0;
        } // disposes the plan runner, then the session (talk key, focus watcher, pipeline)
    }
}
