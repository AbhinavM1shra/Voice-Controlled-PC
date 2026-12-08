using System.Text.RegularExpressions;
using System.Threading.Channels;
using VoicePc.Activation;
using VoicePc.Activation.Endpointing;
using VoicePc.Activation.Input;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Execution;
using VoicePc.Listen;
using VoicePc.Platform.Windows.Apps;
using VoicePc.Platform.Windows.Audio;
using VoicePc.Platform.Windows.Focus;
using VoicePc.Platform.Windows.Input;
using VoicePc.Recognition;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Routing.Text;
using VoicePc.Speech;
using VoicePc.Tracing;

namespace VoicePc.Bar;

/// <summary>
/// Layers 1–4 wired as vpc-listen wires them (microphone or WAV replay → VAD and endpointer →
/// captions and final transcripts → mode manager and router), plus the talk-key hook and the focus
/// watcher. Problems are reported as <see cref="UserNotice"/>s for the bar instead of console lines.
/// </summary>
internal sealed class VoiceSession : IAsyncDisposable
{
    private readonly ModelSetup.Speech speech;
    private readonly ListeningHost host;
    private readonly RecognitionHost? recognition;
    private readonly JsonlTrace? trace;
    private readonly Dictionary<string, string> appDisplayNames;
    private readonly bool replay;
    private readonly ListenArgs options;
    private readonly Action<UserNotice> notify;
    private TalkKeyHook? talkKey;
    private FocusWatcher? focus;
    private bool disposed;

    private VoiceSession(ListenArgs options, Action<UserNotice> notify, ModelSetup.Speech speech, ListeningHost host,
        RecognitionHost? recognition, RoutingHost? routing, ActivationController activation, PhraseGrammar grammar,
        JsonlTrace? trace, Dictionary<string, string> appDisplayNames)
    {
        this.options = options;
        this.notify = notify;
        this.speech = speech;
        this.host = host;
        this.recognition = recognition;
        this.trace = trace;
        this.appDisplayNames = appDisplayNames;
        Routing = routing;
        Activation = activation;
        Grammar = grammar;
        replay = options.WavPath is not null;
    }

    public ActivationController Activation { get; }

    /// <summary>Layer 4, or null when no speech models were found (Layers 1–2 only).</summary>
    public RoutingHost? Routing { get; }

    public PhraseGrammar Grammar { get; }

    public JsonlTrace? Trace => trace;

    /// <summary>Everything the pipeline publishes, in order.</summary>
    public ChannelReader<SpeechEvent> Events => Routing?.Events ?? host.Events;

    /// <summary>Completes when a replayed file has been processed.</summary>
    public Task Completion => Routing?.Completion ?? host.Completion;

    public bool Replay => replay;

    /// <summary>"Right Shift" for RightShift.</summary>
    public static string TalkKeyName(ListenArgs options) => Spaced(KeyNames.Describe(options.TalkKey));

    /// <summary>The Start-menu name for a normalised {app} value ("chrome" → "Google Chrome"), when known.</summary>
    public string? AppDisplayName(string normalized) => appDisplayNames.TryGetValue(normalized, out var name) ? name : null;

    /// <summary>Loads the models and builds the pipeline (slow: call off the UI thread). Throws when it cannot start.</summary>
    /// <param name="activation">Layer 2's switch, made by the caller so the bar can use it before the models are loaded.</param>
    /// <param name="grammar">The phrases to route with (also what the bar lists as "what can I say").</param>
    public static VoiceSession Create(ListenArgs opts, ActivationController activation, PhraseGrammar grammar, Action<UserNotice> notify)
    {
        bool replay = opts.WavPath is not null;
        string modelsDir = ModelSetup.ResolveModelsDir(opts.ModelsDir, opts.ModelPath);
        string sileroPath = opts.ModelPath is not null ? Path.GetFullPath(opts.ModelPath) : Path.Combine(modelsDir, "silero_vad.onnx");
        if (!File.Exists(sileroPath))
        {
            throw new FileNotFoundException($"{sileroPath} not found. Run scripts\\get-models.ps1, or pass --models <folder>.");
        }

        var defaults = new EndpointerOptions();
        var listeningOptions = new ListeningOptions
        {
            Endpointer = defaults with
            {
                CommandPause = opts.CommandPauseMs is int c ? TimeSpan.FromMilliseconds(c) : defaults.CommandPause,
                DictationPause = opts.DictationPauseMs is int d ? TimeSpan.FromMilliseconds(d) : defaults.DictationPause,
            },
            UseAudioClock = false, // the bar always runs at real speed
        };

        // Installed apps: what {app} may name (Layer 4), what recognition leans towards (Layer 3) and how titles spell them.
        var apps = new AppNameIndex(StartMenuApps.DisplayNames());
        var speech = ModelSetup.LoadSpeech(opts, modelsDir, apps.DisplayNames, ModelSetup.ModePhrases(grammar));
        JsonlTrace? trace = null;
        ListeningHost? host = null;
        RecognitionHost? recognition = null;
        RoutingHost? routing = null;
        try
        {
            TimeSpan start = replay ? TimeSpan.Zero : MonoClock.Now;
            activation.SetMode(opts.Mode, start);
            if (opts.HandsFree || replay)
            {
                activation.SetHandsFree(true, start);
            }
            var vad = new SileroVad(new SileroVadOptions { ModelPath = sileroPath, Threshold = opts.Threshold });
            trace = opts.TracePath is null ? null : new JsonlTrace(opts.TracePath);
            IAudioSource source = replay
                ? new WavFileSource(opts.WavPath!, realTime: true)
                : new WasapiSpeechCapture(new WasapiCaptureOptions
                {
                    DeviceId = opts.DeviceId,
                    Category = opts.Category switch
                    {
                        "default" => CaptureCategory.Default,
                        "communications" => CaptureCategory.Communications,
                        "raw" => CaptureCategory.Raw,
                        _ => CaptureCategory.Speech,
                    },
                    EngineConversion = opts.EngineConversion,
                    EventDriven = opts.EventDriven,
                });
            host = new ListeningHost(source, vad, activation, listeningOptions, trace);
            if (speech.Final is not null || speech.Live is not null)
            {
                recognition = new RecognitionHost(host.Events, speech.Final, speech.Live, speech.Hotwords, new RecognitionOptions(), trace);
                routing = new RoutingHost(recognition.Events, activation, new RoutingOptions
                {
                    CommandPause = listeningOptions.Endpointer.CommandPause,
                    MinConfidence = opts.MinConfidence,
                    StartMode = opts.Mode,
                    FollowFocus = opts.FollowFocus && !replay,
                }, grammar, trace);
                routing.Router.Grammar.Slots.SetVocabulary("app", apps.Contains);
            }
            else
            {
                notify(new UserNotice(MonoClock.Now, NoticeKind.Warning, "No speech models found: only listening works. Run scripts\\get-models.ps1.")
                {
                    Duration = TimeSpan.FromMinutes(5),
                });
            }
            return new VoiceSession(opts, notify, speech, host, recognition, routing, activation, grammar, trace, DisplayNames(apps.DisplayNames));
        }
        catch
        {
            speech.Dispose();
            trace?.Dispose();
            throw;
        }
    }

    /// <summary>Starts listening, the talk key and the focus watcher.</summary>
    public void Start()
    {
        Routing?.Start();
        recognition?.Start();
        host.Start();
        if (!replay)
        {
            talkKey = new TalkKeyHook(Activation, new PushToTalkOptions
            {
                VirtualKey = options.TalkKey,
                Suppress = options.SuppressTalkKey,
            });
            if (talkKey.ShortcutWarning is { } warning)
            {
                notify(new UserNotice(MonoClock.Now, NoticeKind.Warning, warning));
            }
            string key = TalkKeyName(options);
            talkKey.KeyUpLost += _ => notify(new UserNotice(MonoClock.Now, NoticeKind.Warning,
                $"{key}'s release never reached voice control (a Windows prompt or an admin window had the keyboard), so listening stopped."));
            if (Routing is { } routing && options.FollowFocus)
            {
                focus = new FocusWatcher();
                focus.Changed += routing.ReportFocus;
                focus.Failed += message => notify(new UserNotice(MonoClock.Now, NoticeKind.Warning, $"{message}. The mode will not follow focus."));
                focus.Start();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        focus?.Dispose();
        talkKey?.Dispose();
        await host.DisposeAsync().ConfigureAwait(false);
        if (recognition is not null)
        {
            await recognition.DisposeAsync().ConfigureAwait(false);
        }
        if (Routing is not null)
        {
            await Routing.DisposeAsync().ConfigureAwait(false);
        }
        speech.Dispose();
        trace?.Dispose();
    }

    /// <summary>Normalised name → display name, for the full name and the name without its vendor ("edge" → "Microsoft Edge").</summary>
    private static Dictionary<string, string> DisplayNames(IReadOnlyList<string> names)
    {
        string[] vendors = ["microsoft", "google", "mozilla", "adobe", "windows"];
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            var tokens = PhraseNormalizer.Normalize(name).Tokens.Select(t => t.Text).ToList();
            if (tokens.Count == 0)
            {
                continue;
            }
            map.TryAdd(string.Join(' ', tokens), name);
            if (tokens.Count > 1 && vendors.Contains(tokens[0]))
            {
                map.TryAdd(string.Join(' ', tokens.Skip(1)), name);
            }
        }
        return map;
    }

    private static string Spaced(string keyName) => Regex.Replace(keyName, "(?<=[a-z])(?=[A-Z])", " ");
}
