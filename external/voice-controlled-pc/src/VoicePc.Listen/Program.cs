using System.Globalization;
using System.Threading.Channels;
using VoicePc;
using VoicePc.Activation;
using VoicePc.Activation.Endpointing;
using VoicePc.Activation.Input;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Listen;
using VoicePc.Recognition;
using VoicePc.Recognition.Models;
using VoicePc.Recognition.Sherpa;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Speech;
using VoicePc.Tracing;

ListenArgs opts;
try
{
    opts = ListenArgs.Parse(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(ListenArgs.Usage);
    return 2;
}

if (opts.Help)
{
    Console.WriteLine(ListenArgs.Usage);
    return 0;
}

bool replay = opts.WavPath is not null;
if (!replay && !OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("The microphone needs Windows. On this OS, replay a recording with --wav <file>.");
    return 2;
}
if (opts.ListDevices)
{
    if (OperatingSystem.IsWindows())
    {
        WindowsSupport.ListDevices();
        return 0;
    }
    Console.Error.WriteLine("--list-devices needs Windows.");
    return 2;
}

string modelsDir = ModelSetup.ResolveModelsDir(opts.ModelsDir, opts.ModelPath);
string modelPath = opts.ModelPath is not null ? Path.GetFullPath(opts.ModelPath) : Path.Combine(modelsDir, "silero_vad.onnx");
if (!File.Exists(modelPath))
{
    Console.Error.WriteLine($"{modelPath} not found. Run scripts/get-models.ps1 (Windows) or scripts/get-models.sh, or pass --models <dir>.");
    return 3;
}

// Layer 4's grammar: a commands.yaml (--commands, $VOICEPC_COMMANDS, or data/commands.yaml searched upwards).
PhraseGrammar grammar;
try
{
    string commandsPath = CommandsYaml.Find(opts.CommandsPath);
    grammar = CommandsYaml.CreateGrammar(commandsPath);
    Console.WriteLine($"Grammar: {grammar.Entries.Count()} commands from {commandsPath}");
}
catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
{
    Console.Error.WriteLine(ex.Message);
    return 3;
}

var defaults = new EndpointerOptions();
var options = new ListeningOptions
{
    Endpointer = defaults with
    {
        CommandPause = opts.CommandPauseMs is int c ? TimeSpan.FromMilliseconds(c) : defaults.CommandPause,
        DictationPause = opts.DictationPauseMs is int d ? TimeSpan.FromMilliseconds(d) : defaults.DictationPause,
    },
    UseAudioClock = replay && !opts.RealTime,
};

// Installed apps: what an {app} slot may name (Layer 4) and what recognition is biased towards (Layer 3).
// A stand-in for Layer 7's app index: Start-menu shortcuts on Windows, plus Windows' own apps.
var apps = new AppNameIndex(OperatingSystem.IsWindows() ? WindowsSupport.StartMenuAppNames() : []);

// Layer 3: the models it finds (or was told to use).
ModelSetup.Speech speech;
try
{
    speech = ModelSetup.LoadSpeech(opts, modelsDir, apps.DisplayNames, ModelSetup.ModePhrases(grammar));
}
catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or ArgumentException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return 3;
}
bool layers34 = speech.Final is not null || speech.Live is not null;

var activation = new ActivationController();
// Replayed files are listened to hands-free from their first sample; TimeSpan.Zero is before any audio.
TimeSpan startTime = replay ? TimeSpan.Zero : MonoClock.Now;
activation.SetMode(opts.Mode, startTime);
bool handsFree = opts.HandsFree || replay;
if (handsFree)
{
    activation.SetHandsFree(true, startTime);
}

SileroVad vad;
try
{
    vad = new SileroVad(new SileroVadOptions { ModelPath = modelPath, Threshold = opts.Threshold });
}
catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
{
    Console.Error.WriteLine(ex.Message);
    speech.Dispose();
    return 3;
}

using var trace = opts.TracePath is null ? null : new JsonlTrace(opts.TracePath);
IAudioSource source = replay
    ? new WavFileSource(opts.WavPath!, realTime: opts.RealTime)
    : WindowsSupport.CreateMicrophone(opts);

var view = new ConsoleView(opts.Mode, handsFree) { PlaybackEnabled = opts.Playback && OperatingSystem.IsWindows() };
var playbackQueue = Channel.CreateUnbounded<float[]>();
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

bool audioClock = replay && !opts.RealTime;
var host = new ListeningHost(source, vad, activation, options, trace);
RecognitionHost? recognition = layers34
    ? new RecognitionHost(host.Events, speech.Final, speech.Live, speech.Hotwords, new RecognitionOptions { UseAudioClock = audioClock }, trace)
    : null;
RoutingHost? routing = recognition is null ? null : new RoutingHost(recognition.Events, activation, grammar, new RoutingOptions
{
    CommandPause = options.Endpointer.CommandPause,
    MinConfidence = opts.MinConfidence,
    StartMode = opts.Mode,
    FollowFocus = opts.FollowFocus && !replay,
}, trace: trace, useEventTime: audioClock);
routing?.Router.Grammar.Slots.SetVocabulary("app", apps.Contains);
ChannelReader<SpeechEvent> events = routing?.Events ?? host.Events;
Task pipelineDone = routing?.Completion ?? host.Completion;

IDisposable? talkKey = null;
IDisposable? focus = null;
try
{
    routing?.Start();
    recognition?.Start();
    host.Start();
    view.Info($"Silero VAD: {modelPath}");
    foreach (string line in speech.Describe())
    {
        view.Info(line);
    }
    if (!replay && OperatingSystem.IsWindows())
    {
        talkKey = WindowsSupport.CreateTalkKey(activation, opts, view, out string keyName, out string? pausedShortcuts);
        view.Info($"Hold {keyName} to talk ({KeyNames.WithShift(opts.TalkKey)}: force typing). Double-tap {keyName} for hands-free. " +
                  "Keys here: H hands-free, M mode, A follow focus, P playback, C/Esc cancel, Q quit.");
        if (pausedShortcuts is not null)
        {
            view.Info($"[keys] Windows shortcuts paused while {keyName} is the talk key: {pausedShortcuts}. Restored on exit.");
        }
        if (routing is not null && opts.FollowFocus)
        {
            focus = WindowsSupport.CreateFocusWatcher(routing, view);
        }
    }

    Task reader = Task.Run(async () =>
    {
        await foreach (var e in events.ReadAllAsync())
        {
            view.Handle(e);
            if (e is UtteranceEnded ended && view.PlaybackEnabled && ended.Segment.EndReason != SegmentEndReason.Cancelled)
            {
                playbackQueue.Writer.TryWrite(ended.Segment.Samples);
            }
        }
    });

    Task player = Task.Run(async () =>
    {
        await foreach (var samples in playbackQueue.Reader.ReadAllAsync())
        {
            if (!OperatingSystem.IsWindows())
            {
                continue;
            }
            activation.BeginPlayback(); // half-duplex: do not transcribe our own playback
            try
            {
                await WindowsSupport.PlayAsync(samples, stop.Token);
            }
            catch (Exception ex)
            {
                view.Info($"[playback] {ex.Message}");
            }
            finally
            {
                activation.EndPlayback();
            }
        }
    });

    if (replay)
    {
        await Task.WhenAny(pipelineDone, Task.Delay(Timeout.Infinite, stop.Token));
    }
    else
    {
        await KeyLoop(activation, routing, view, stop.Token);
    }

    focus?.Dispose();
    focus = null;
    talkKey?.Dispose();
    talkKey = null;
    await host.DisposeAsync();
    if (recognition is not null)
    {
        await recognition.DisposeAsync();
    }
    if (routing is not null)
    {
        await routing.DisposeAsync();
    }
    await reader;
    playbackQueue.Writer.TryComplete();
    await player;
}
finally
{
    focus?.Dispose();
    talkKey?.Dispose();
    speech.Dispose();
}

PrintSummary(view);
return 0;

static async Task KeyLoop(ActivationController activation, RoutingHost? routing, ConsoleView view, CancellationToken stop)
{
    if (Console.IsInputRedirected)
    {
        await Task.Delay(Timeout.Infinite, stop).ContinueWith(_ => { });
        return;
    }
    var modes = Enum.GetValues<RecognitionMode>().Where(m => m != RecognitionMode.Spelling).ToArray(); // Spelling is shelved
    while (!stop.IsCancellationRequested)
    {
        if (!Console.KeyAvailable)
        {
            try
            {
                await Task.Delay(50, stop);
            }
            catch (TaskCanceledException)
            {
                return;
            }
            continue;
        }
        var key = Console.ReadKey(intercept: true).Key;
        switch (key)
        {
            case ConsoleKey.Q:
                return;
            case ConsoleKey.H:
                activation.ToggleHandsFree();
                break;
            case ConsoleKey.M when routing is not null:
                // Through Layer 4, so the router and Layer 2 agree on the mode.
                routing.Request(routing.Mode switch
                {
                    RecognitionMode.Command => ControlAction.DictationMode,
                    RecognitionMode.Dictation => ControlAction.Sleep, // Spelling is shelved
                    RecognitionMode.Spelling => ControlAction.Sleep,
                    _ => ControlAction.CommandMode,
                });
                break;
            case ConsoleKey.M:
                var next = modes[(Array.IndexOf(modes, activation.Mode) + 1) % modes.Length];
                activation.SetMode(next);
                view.Info($"[mode] {next} — endpoint pause {new EndpointerOptions().PauseFor(next).TotalMilliseconds:F0} ms (defaults)");
                break;
            case ConsoleKey.A when routing is not null:
                routing.Request(ControlAction.AutoMode);
                break;
            case ConsoleKey.P:
                view.PlaybackEnabled = !view.PlaybackEnabled && OperatingSystem.IsWindows();
                view.Info($"[playback] {(view.PlaybackEnabled ? "on" : "off")}");
                break;
            case ConsoleKey.C or ConsoleKey.Escape:
                if (routing is not null)
                {
                    routing.RequestStop();
                }
                else
                {
                    activation.CancelUtterance();
                }
                break;
        }
    }
}

static void PrintSummary(ConsoleView view)
{
    var segments = view.Segments;
    if (segments.Count == 0)
    {
        Console.WriteLine();
        Console.WriteLine("No utterances.");
        return;
    }
    var ci = CultureInfo.InvariantCulture;
    double speechSeconds = segments.Sum(s => s.SpeechDuration.TotalSeconds);
    Console.WriteLine();
    Console.WriteLine(string.Format(ci, "{0} utterance(s), {1:F1} s of speech. End reasons: {2}.",
        segments.Count, speechSeconds,
        string.Join(", ", segments.GroupBy(s => s.EndReason).Select(g => $"{g.Key} {g.Count()}"))));
    var latencies = segments.Where(s => s.EndReason == SegmentEndReason.Pause)
        .Select(s => (s.EmittedAt - s.SpeechEnd).TotalMilliseconds).Order().ToList();
    if (latencies.Count > 0)
    {
        Console.WriteLine(string.Format(ci, "Speech end → segment out (pause endings): median {0:F0} ms, max {1:F0} ms.",
            latencies[latencies.Count / 2], latencies[^1]));
    }
    if (view.Finals.Count > 0)
    {
        var decode = view.Finals.Select(f => f.Transcript.DecodeTime.TotalMilliseconds).Order().ToList();
        var final = view.Finals.Where(f => f.Segment.EndReason == SegmentEndReason.Pause)
            .Select(f => (f.Time - f.Segment.SpeechEnd).TotalMilliseconds).Order().ToList();
        Console.WriteLine(string.Format(ci, "Final pass ({0}): decode median {1:F0} ms, p95 {2:F0} ms.",
            view.Finals[0].Transcript.Model, Percentile(decode, 0.5), Percentile(decode, 0.95)));
        if (final.Count > 0)
        {
            Console.WriteLine(string.Format(ci, "Speech end → final transcript (pause endings): median {0:F0} ms, p95 {1:F0} ms.",
                Percentile(final, 0.5), Percentile(final, 0.95)));
        }
    }
    if (view.Routes.Count > 0)
    {
        Console.WriteLine("Routes: " + string.Join(", ", view.Routes.GroupBy(ConsoleView.KindOf).Select(g => $"{g.Key} {g.Count()}")) + ".");
    }

    static double Percentile(List<double> sorted, double p) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
}
