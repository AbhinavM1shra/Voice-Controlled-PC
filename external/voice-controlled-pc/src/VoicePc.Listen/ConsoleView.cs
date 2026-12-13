using System.Globalization;
using System.Text;
using VoicePc.Routing;
using VoicePc.Speech;

namespace VoicePc.Listen;

/// <summary>
/// Prints the pipeline's events: one line per utterance (Layer 2), its final transcript (Layer 3)
/// and what the router did with it (Layer 4), plus a live status line with the caption while the
/// user speaks (when attached to a console).
/// </summary>
internal sealed class ConsoleView
{
    private readonly object gate = new();
    private readonly bool live;
    private TimeSpan? origin;
    private string device = "(no microphone yet)";
    private string state = "starting";
    private bool talkKey;
    private bool handsFree;
    private bool muted;
    private bool gateOpen;
    private RecognitionMode mode;
    private ModePolicy? policy;
    private float levelDb = -120;
    private float floorDb = -120;
    private bool speech;
    private bool inUtterance;
    private string caption = "";
    private int lastStatusLength;

    public ConsoleView(RecognitionMode mode, bool handsFree)
    {
        this.mode = mode;
        this.handsFree = handsFree;
        live = !Console.IsOutputRedirected;
    }

    public List<AudioSegment> Segments { get; } = [];

    public List<TranscriptFinal> Finals { get; } = [];

    public List<RouteEvent> Routes { get; } = [];

    public bool PlaybackEnabled { get; set; }

    public void Info(string message) => WriteLine(message);

    public void Handle(SpeechEvent e)
    {
        origin ??= e.Time;
        switch (e)
        {
            case CaptureStatusChanged c:
                device = c.Status.DeviceName ?? device;
                state = c.Status.State.ToString().ToLowerInvariant();
                var text = new StringBuilder($"[mic] {c.Status.State}");
                if (c.Status.DeviceName is not null)
                {
                    text.Append($": {c.Status.DeviceName}");
                }
                if (c.Status.Format is not null)
                {
                    text.Append($" · {c.Status.Format}");
                }
                if (c.Status.Detail is not null)
                {
                    text.Append($" · {c.Status.Detail}");
                }
                if (c.Status.DeviceMuted)
                {
                    text.Append(" · MUTED in Windows: unmute it (mic-mute key or Quick Settings) to be heard");
                }
                WriteLine(text.ToString());
                break;
            case ListeningEnded le when le.Utterances == 0 && le.Silent:
                WriteLine($"[mic] Heard nothing for {le.Duration.TotalSeconds:0.0} s: the microphone sent only silence. Is it muted (mic-mute key, Quick Settings)?");
                break;
            case ActivationChanged a:
                talkKey = a.TalkKeyHeld;
                handsFree = a.HandsFree;
                muted = a.Muted;
                mode = a.Mode;
                gateOpen = a.GateOpen;
                Redraw();
                break;
            case InputLevel l:
                levelDb = l.RmsDbfs;
                floorDb = l.NoiseFloorDbfs;
                speech = l.Speech;
                gateOpen = l.GateOpen;
                Redraw();
                break;
            case UtteranceStarted:
                inUtterance = true;
                caption = "";
                Redraw();
                break;
            case UtteranceEnded ended:
                inUtterance = false;
                Segments.Add(ended.Segment);
                WriteLine(Describe(ended.Segment));
                break;
            case TranscriptPartial p:
                caption = p.Text;
                Redraw();
                break;
            case TranscriptFinal f:
                caption = "";
                Finals.Add(f);
                WriteLine(Describe(f));
                break;
            case RouteEvent r:
                Routes.Add(r);
                WriteLine("      → " + Describe(r));
                break;
            case RoutingModeChanged m:
                mode = m.Mode;
                policy = m.Policy;
                WriteLine($"[mode] {m.Mode.ToString().ToLowerInvariant()}" +
                          (m.Policy == ModePolicy.Auto ? " (follows focus)" : " (fixed)") + $" — {m.Reason}");
                break;
            case FocusChanged fc:
                WriteLine($"[focus] {(fc.Focus.IsTextInput ? "text field" : "not a text field")}" +
                          $"{(fc.Focus.IsPassword ? " (password)" : "")} · {fc.Focus.ControlType ?? "?"} in {fc.Focus.Application ?? "?"}");
                break;
            case RecognitionError err:
                WriteLine($"[asr] #{err.UtteranceId}: {err.Message}");
                break;
            case AudioDropped d:
                WriteLine($"[warn] {d.Packets} audio packet(s) dropped: {d.Reason}");
                break;
        }
    }

    public string Describe(AudioSegment s)
    {
        string trigger = s.Trigger switch
        {
            ActivationTrigger.PushToTalk => s.ShiftHeld ? "talk-key+shift" : "talk-key",
            ActivationTrigger.HandsFree => "hands-free",
            _ => s.Trigger.ToString(),
        };
        TimeSpan at = s.SpeechStart - (origin ?? s.StartTime);
        return string.Create(CultureInfo.InvariantCulture,
            $"#{s.Id,-3} at {Sec(at),7}  {trigger,-14} {s.Mode.ToString().ToLowerInvariant(),-9} " +
            $"audio {Sec(s.Duration)} (speech {Sec(s.SpeechDuration)}, {s.VoicedSpans.Count} run{(s.VoicedSpans.Count == 1 ? "" : "s")})  " +
            $"pause before {Sec(s.PauseBefore)} after {Sec(s.PauseAfter)}  end {s.EndReason}" +
            $"{(s.ContinuesPrevious ? " (continues)" : "")}  " +
            $"speech {s.SpeechLevelDbfs:F0} dBFS, peak {s.PeakDbfs:F0}, noise {s.NoiseFloorDbfs:F0}  " +
            $"endpoint +{(s.EmittedAt - s.SpeechEnd).TotalMilliseconds:F0} ms");
    }

    public static string Describe(TranscriptFinal f)
    {
        var t = f.Transcript;
        string confidence = t.Confidence is float c ? string.Create(CultureInfo.InvariantCulture, $"conf {c:F2} · ") : "";
        string gain = t.GainDb > 0.5f ? string.Create(CultureInfo.InvariantCulture, $" · +{t.GainDb:F0} dB") : "";
        string hot = t.Hotwords > 0 ? $" · {t.Hotwords} hotwords" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"   \"{t.Text}\"  {confidence}{t.Model} decode {t.DecodeTime.TotalMilliseconds:F0} ms · " +
            $"+{(f.Time - f.Segment.SpeechEnd).TotalMilliseconds:F0} ms after speech{gain}{hot}");
    }

    public static string Describe(RouteEvent r)
    {
        string why = r.Reason switch
        {
            RouteReason.NotIsolated => " (matched a command but had no pause around it)",
            RouteReason.LowConfidence => " (matched a command but recognition was not confident)",
            RouteReason.TypeEscape => " (\"type\")",
            RouteReason.ShiftEscape => " (Shift)",
            RouteReason.CommandEscape => " (\"command\")",
            RouteReason.IsolatedExactPhrase => " (isolated exact phrase)",
            RouteReason.CommandChain => " (one of several commands in this utterance)",
            _ => "",
        };
        return r switch
        {
            CommandRoute c when c.Match is { Exact: false } m => $"command {m.Id}{Slots(m)}{why} — value not recognised; Layer 5 to resolve (fuzzy match / \"Did you mean…?\")",
            CommandRoute c when c.Match is { } m => $"command {m.Id}{Slots(m)}{why}",
            CommandRoute c => $"command, no grammar match → Layer 5 (LLM / \"Did you mean…?\"): \"{c.Normalized}\"{why}",
            DictationCommandRoute d => $"dictation command {d.Match.Id}{Slots(d.Match)}{why}",
            DictationTextRoute t => $"text \"{t.Text}\"{why}",
            SpellingRoute s => s.Action == SpellingAction.Characters ? $"spell \"{s.Characters}\"" : $"spelling {s.Action.ToString().ToLowerInvariant()}{(s.Action == SpellingAction.Backspace ? " " + s.Characters : "")}",
            ControlRoute ctl => $"control: {ctl.Action}{why}",
            IgnoredRoute ig => $"ignored ({ig.Detail})",
            _ => r.ToString(),
        };
    }

    public static string KindOf(RouteEvent r) => r switch
    {
        CommandRoute => "command",
        DictationCommandRoute => "dictation command",
        DictationTextRoute => "text",
        SpellingRoute => "spelling",
        ControlRoute => "control",
        _ => "ignored",
    };

    private static string Slots(CommandMatch m) =>
        m.Slots.Count == 0 ? "" : " {" + string.Join(", ", m.Slots.Select(kv => $"{kv.Key}={kv.Value}")) + "}";

    private static string Sec(TimeSpan t) =>
        t > TimeSpan.FromHours(1) ? "long" : t.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + "s";

    private void Redraw()
    {
        if (!live)
        {
            return;
        }
        lock (gate)
        {
            DrawStatus();
        }
    }

    private void WriteLine(string text)
    {
        lock (gate)
        {
            if (live)
            {
                ClearStatus();
            }
            Console.WriteLine(text);
            if (live)
            {
                DrawStatus();
            }
        }
    }

    private void DrawStatus()
    {
        string listening = muted ? "MUTED (playback)"
            : inUtterance ? "UTTERANCE"
            : gateOpen ? (talkKey ? "LISTENING (talk key)" : "LISTENING (hands-free)")
            : "idle";
        int bars = (int)Math.Clamp((levelDb + 70) / 5, 0, 14);
        string meter = new string('#', bars) + new string('.', 14 - bars);
        string modeText = mode.ToString().ToLowerInvariant() + (policy == ModePolicy.Auto ? "*" : "");
        string captionText = caption.Length > 0 ? $" | “{caption}”" : "";
        string line = string.Create(CultureInfo.InvariantCulture,
            $"[{state}] {Truncate(device, 24)} | {listening} | hands-free {(handsFree ? "on" : "off")} | {modeText} " +
            $"| [{meter}] {levelDb,4:F0} dB{(speech ? " | speech" : "")}{(PlaybackEnabled ? " | playback" : "")}{captionText}");
        int width = Math.Max(20, SafeWidth() - 1);
        if (line.Length > width)
        {
            // Keep the end of the caption visible: it is what the user is saying now.
            line = caption.Length > 0 && width > 40 ? line[..(width / 2)] + "…" + line[^(width - width / 2 - 1)..] : line[..width];
        }
        Console.Write("\r" + line.PadRight(Math.Max(line.Length, lastStatusLength)));
        lastStatusLength = line.Length;
    }

    private void ClearStatus()
    {
        if (lastStatusLength > 0)
        {
            Console.Write("\r" + new string(' ', lastStatusLength) + "\r");
            lastStatusLength = 0;
        }
    }

    private static int SafeWidth()
    {
        try
        {
            return Console.WindowWidth;
        }
        catch
        {
            return 120;
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
