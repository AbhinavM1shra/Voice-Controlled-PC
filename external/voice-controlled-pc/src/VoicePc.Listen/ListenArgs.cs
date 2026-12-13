using System.Globalization;
using VoicePc.Activation.Input;

namespace VoicePc.Listen;

/// <summary>Command-line options.</summary>
internal sealed class ListenArgs
{
    public bool ListDevices { get; private set; }
    public string? DeviceId { get; private set; }
    public string Category { get; private set; } = "speech";
    public bool EngineConversion { get; private set; } = true;
    public bool EventDriven { get; private set; }
    public int TalkKey { get; private set; } = KeyNames.RightShift;
    public bool SuppressTalkKey { get; private set; } = true;
    public bool HandsFree { get; private set; }
    public RecognitionMode Mode { get; private set; } = RecognitionMode.Command;
    public string? ModelPath { get; private set; }
    public string? ModelsDir { get; private set; }
    public string? WavPath { get; private set; }
    public bool RealTime { get; private set; }
    public string? TracePath { get; private set; }
    public bool Playback { get; private set; }
    public float Threshold { get; private set; } = 0.5f;
    public int? CommandPauseMs { get; private set; }
    public int? DictationPauseMs { get; private set; }
    public string Asr { get; private set; } = "auto";
    public string Live { get; private set; } = "auto";
    public string? HotwordsPath { get; private set; }
    public string? CommandsPath { get; private set; }
    public bool Hotwords { get; private set; } = true;
    public int AsrThreads { get; private set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
    public float MinConfidence { get; private set; } = 0.6f;
    public bool FollowFocus { get; private set; } = true;
    public bool VerifyModels { get; private set; }
    public bool OrtSpin { get; private set; }
    public bool Help { get; private set; }

    public const string Usage = """
        vpc-listen — Layers 1–4 harness (microphone → VAD → speech recognition → router)

        Audio and activation (Layers 1–2)
          --wav <file>             Replay a WAV file instead of the microphone (hands-free gate)
          --realtime               With --wav: replay at real speed (default: as fast as possible)
          --list-devices           List microphones and exit (Windows)
          --device <id>            Use this microphone (default: follow the default recording device)
          --category <c>           speech (default) | default | communications | raw
          --no-engine-convert      Capture the device mix format and resample to 16 kHz in the app
          --event-driven           Event-driven WASAPI reads (default: poll every 40 ms)
          --talk-key <key>         Talk key (default RightShift). Also RightCtrl, RightAlt, F9, CapsLock, 0xA1 ...
          --no-suppress            Let the talk key reach the focused app
          --hands-free             Start with hands-free listening on (double-tap the talk key to toggle)
          --command-pause <ms>     Pause that ends a command, and that must surround a command while
                                   dictating (default 300)
          --dictation-pause <ms>   Endpoint pause in dictation mode (default 800)
          --threshold <p>          Silero speech threshold (default 0.5)
          --model <path>           silero_vad.onnx (default: <models>/silero_vad.onnx)
          --playback               Play each utterance back after it ends (listening pauses meanwhile)

        Speech recognition (Layer 3)
          --models <dir>           Models folder (default: models/, searched upwards; or $VOICEPC_MODELS)
          --asr <name>             Final pass: parakeet (default when present) | moonshine-base | none
          --live <name>            Live captions: fastconformer (default when present) | none
          --hotwords <file>        More phrases to bias recognition towards, one per line (names, jargon)
          --no-hotwords            Do not bias recognition towards app names (greedy search, a little faster)
          --asr-threads <n>        Threads for the final pass (default: half the cores, at most 4)
          --verify-models          Check the models' SHA-256 at start-up (slow; sizes are always checked)
          --ort-spin               Let ONNX Runtime's threads spin (off by default: slow on Intel hybrid CPUs)

        Router (Layer 4)
          --commands <file>        The command grammar, a commands.yaml (default: data/commands.yaml searched
                                   upwards from the app and the current folder; or $VOICEPC_COMMANDS)
          --mode <m>               Start in command (default) | dictation | sleep
          --manual-mode            Do not switch between command and dictation mode by focus
          --min-confidence <p>     Word confidence needed for a command while dictating (default 0.6)

          --trace <file.jsonl>     Append a JSONL trace of events (timings, levels and transcripts; never audio)

        Keys while running: H hands-free · M next mode · A follow focus again · P playback · C or Esc cancel · Q quit
        """;

    public static ListenArgs Parse(string[] args)
    {
        var a = new ListenArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{arg} needs a value.");
            switch (arg.ToLowerInvariant())
            {
                case "-h" or "--help" or "/?":
                    a.Help = true;
                    break;
                case "--list-devices":
                    a.ListDevices = true;
                    break;
                case "--device":
                    a.DeviceId = Next();
                    break;
                case "--category":
                    a.Category = Next().ToLowerInvariant();
                    if (a.Category is not ("speech" or "default" or "communications" or "raw"))
                    {
                        throw new ArgumentException("--category must be speech, default, communications or raw.");
                    }
                    break;
                case "--no-engine-convert":
                    a.EngineConversion = false;
                    break;
                case "--event-driven":
                    a.EventDriven = true;
                    break;
                case "--talk-key":
                    a.TalkKey = KeyNames.Parse(Next());
                    break;
                case "--no-suppress":
                    a.SuppressTalkKey = false;
                    break;
                case "--hands-free":
                    a.HandsFree = true;
                    break;
                case "--mode":
                    a.Mode = Enum.Parse<RecognitionMode>(Next(), ignoreCase: true);
                    if (a.Mode == RecognitionMode.Spelling)
                    {
                        throw new ArgumentException("Spelling mode is shelved for now: use --mode command, dictation or sleep.");
                    }
                    break;
                case "--command-pause":
                    a.CommandPauseMs = int.Parse(Next(), CultureInfo.InvariantCulture);
                    break;
                case "--dictation-pause":
                    a.DictationPauseMs = int.Parse(Next(), CultureInfo.InvariantCulture);
                    break;
                case "--threshold":
                    a.Threshold = float.Parse(Next(), CultureInfo.InvariantCulture);
                    break;
                case "--model":
                    a.ModelPath = Next();
                    break;
                case "--models":
                    a.ModelsDir = Next();
                    break;
                case "--wav":
                    a.WavPath = Next();
                    break;
                case "--realtime":
                    a.RealTime = true;
                    break;
                case "--trace":
                    a.TracePath = Next();
                    break;
                case "--playback":
                    a.Playback = true;
                    break;
                case "--asr":
                    a.Asr = Next().ToLowerInvariant();
                    break;
                case "--live":
                    a.Live = Next().ToLowerInvariant();
                    break;
                case "--hotwords":
                    a.HotwordsPath = Next();
                    break;
                case "--commands":
                    a.CommandsPath = Next();
                    break;
                case "--no-hotwords":
                    a.Hotwords = false;
                    break;
                case "--asr-threads":
                    a.AsrThreads = Math.Max(1, int.Parse(Next(), CultureInfo.InvariantCulture));
                    break;
                case "--verify-models":
                    a.VerifyModels = true;
                    break;
                case "--ort-spin":
                    a.OrtSpin = true;
                    break;
                case "--min-confidence":
                    a.MinConfidence = float.Parse(Next(), CultureInfo.InvariantCulture);
                    break;
                case "--manual-mode":
                    a.FollowFocus = false;
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{arg}'. Use --help.");
            }
        }
        return a;
    }
}
