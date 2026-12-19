using System.Text;
using System.Text.Json;
using VoicePc.Execution;
using VoicePc.Routing;
using VoicePc.Speech;

namespace VoicePc.Tracing;

/// <summary>
/// Appends one JSON object per line. The architecture doc measures every latency from this trace
/// (Layer 10 "Events"). Audio is never written: segments are logged by their timings and levels only.
/// From Layer 3 on, records carry the recognised text (the trace is opt-in and stays on the laptop;
/// *.jsonl is git-ignored). Thread-safe.
/// </summary>
public sealed class JsonlTrace : IDisposable
{
    private readonly object gate = new();
    private readonly Stream stream;
    private readonly Utf8JsonWriter writer;
    private static readonly byte[] NewLine = "\n"u8.ToArray();

    public JsonlTrace(string path)
        : this(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
    {
    }

    public JsonlTrace(Stream stream)
    {
        this.stream = stream;
        writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false });
    }

    /// <summary>Writes one record: {"t": seconds, "type": ..., fields...}.</summary>
    public void Write(string type, TimeSpan time, Action<Utf8JsonWriter>? fields = null)
    {
        lock (gate)
        {
            writer.Reset(stream);
            writer.WriteStartObject();
            writer.WriteNumber("t", Math.Round(time.TotalSeconds, 4));
            writer.WriteString("type", type);
            fields?.Invoke(writer);
            writer.WriteEndObject();
            writer.Flush();
            stream.Write(NewLine);
            stream.Flush();
        }
    }

    /// <summary>Writes a Layer 2 event. <see cref="UtteranceAudio"/> and <see cref="InputLevel"/> are skipped (too frequent, and audio is never logged).</summary>
    public void Write(SpeechEvent e)
    {
        switch (e)
        {
            case UtteranceStarted s:
                Write("utterance_started", s.Time, w =>
                {
                    w.WriteNumber("id", s.UtteranceId);
                    w.WriteNumber("activation", s.ActivationId);
                    w.WriteNumber("speech_start", Seconds(s.SpeechStart));
                    w.WriteNumber("pause_before", Seconds(s.PauseBefore));
                    w.WriteString("trigger", s.Trigger.ToString());
                    w.WriteString("mode", s.Mode.ToString());
                    w.WriteBoolean("shift", s.ShiftHeld);
                    w.WriteBoolean("continues", s.ContinuesPrevious);
                });
                break;
            case UtteranceEnded ended:
                var g = ended.Segment;
                Write("utterance_ended", ended.Time, w =>
                {
                    w.WriteNumber("id", g.Id);
                    w.WriteNumber("activation", g.ActivationId);
                    w.WriteNumber("start", Seconds(g.StartTime));
                    w.WriteNumber("speech_start", Seconds(g.SpeechStart));
                    w.WriteNumber("speech_end", Seconds(g.SpeechEnd));
                    w.WriteNumber("end", Seconds(g.EndTime));
                    w.WriteNumber("duration", Seconds(g.Duration));
                    w.WriteNumber("pause_before", Seconds(g.PauseBefore));
                    w.WriteNumber("pause_after", Seconds(g.PauseAfter));
                    // From the end of speech to the moment Layer 2 handed the segment over.
                    w.WriteNumber("endpoint_latency", Seconds(g.EmittedAt - g.SpeechEnd));
                    w.WriteString("trigger", g.Trigger.ToString());
                    w.WriteString("mode", g.Mode.ToString());
                    w.WriteString("end_reason", g.EndReason.ToString());
                    w.WriteBoolean("shift", g.ShiftHeld);
                    w.WriteBoolean("continues", g.ContinuesPrevious);
                    w.WriteNumber("voiced_spans", g.VoicedSpans.Count);
                    w.WriteNumber("speech_dbfs", Math.Round(g.SpeechLevelDbfs, 1));
                    w.WriteNumber("peak_dbfs", Math.Round(g.PeakDbfs, 1));
                    w.WriteNumber("noise_dbfs", Math.Round(g.NoiseFloorDbfs, 1));
                });
                break;
            case ActivationChanged a:
                Write("activation", a.Time, w =>
                {
                    w.WriteBoolean("talk_key", a.TalkKeyHeld);
                    w.WriteBoolean("hands_free", a.HandsFree);
                    w.WriteBoolean("muted", a.Muted);
                    w.WriteString("mode", a.Mode.ToString());
                    w.WriteBoolean("gate_open", a.GateOpen);
                });
                break;
            case CaptureStatusChanged c:
                Write("capture", c.Time, w =>
                {
                    w.WriteString("state", c.Status.State.ToString());
                    w.WriteString("device", c.Status.DeviceName);
                    w.WriteString("format", c.Status.Format);
                    w.WriteString("detail", c.Status.Detail);
                    w.WriteBoolean("muted", c.Status.DeviceMuted);
                });
                break;
            case ListeningEnded l:
                // One per talk-key hold or hands-free period: what the microphone gave while listening.
                Write("listening", l.Time, w =>
                {
                    w.WriteNumber("activation", l.ActivationId);
                    w.WriteString("trigger", l.Trigger.ToString());
                    w.WriteNumber("start", Seconds(l.Start));
                    w.WriteNumber("end", Seconds(l.End));
                    w.WriteNumber("duration", Seconds(l.Duration));
                    w.WriteString("end_reason", l.Reason.ToString());
                    w.WriteNumber("utterances", l.Utterances);
                    w.WriteNumber("frames", l.Frames);
                    w.WriteNumber("speech_frames", l.SpeechFrames);
                    w.WriteNumber("silent_frames", l.SilentFrames);
                    w.WriteNumber("peak_dbfs", Math.Round(l.PeakDbfs, 1));
                    w.WriteNumber("level_dbfs", Math.Round(l.LevelDbfs, 1));
                    w.WriteBoolean("silent", l.Silent);
                });
                break;
            case AudioDropped d:
                Write("audio_dropped", d.Time, w =>
                {
                    w.WriteNumber("packets", d.Packets);
                    w.WriteString("reason", d.Reason);
                });
                break;
            case TranscriptPartial p:
                Write("transcript_partial", p.Time, w =>
                {
                    w.WriteNumber("id", p.UtteranceId);
                    w.WriteNumber("audio", Seconds(p.AudioDuration));
                    w.WriteString("text", p.Text);
                });
                break;
            case TranscriptFinal f:
                Write("transcript_final", f.Time, w =>
                {
                    var t = f.Transcript;
                    w.WriteNumber("id", f.Segment.Id);
                    w.WriteString("text", t.Text);
                    w.WriteString("model", t.Model);
                    if (t.Confidence is float c)
                    {
                        w.WriteNumber("confidence", Math.Round(c, 3));
                    }
                    w.WriteNumber("words", t.Words.Count);
                    w.WriteNumber("hotwords", t.Hotwords);
                    w.WriteNumber("gain_db", Math.Round(t.GainDb, 1));
                    w.WriteNumber("decode", Seconds(t.DecodeTime));
                    if (t.EarlyDecode)
                    {
                        w.WriteBoolean("early_decode", true);
                    }
                    // From the end of speech to the final transcript: endpoint pause + decode + queueing.
                    w.WriteNumber("final_latency", Seconds(f.Time - f.Segment.SpeechEnd));
                    if (t.LiveText is not null)
                    {
                        w.WriteString("live_text", t.LiveText);
                    }
                    if (t.Ignored is not null)
                    {
                        w.WriteString("ignored", t.Ignored);
                        if (t.IgnoredText is not null)
                        {
                            w.WriteString("ignored_text", t.IgnoredText);
                        }
                    }
                });
                break;
            case RouteEvent r:
                Write("route", r.Time, w =>
                {
                    w.WriteNumber("id", r.UtteranceId);
                    w.WriteString("kind", r switch
                    {
                        CommandRoute => "command",
                        DictationTextRoute => "text",
                        DictationCommandRoute => "dictation_command",
                        SpellingRoute => "spelling",
                        ControlRoute => "control",
                        _ => "ignored",
                    });
                    w.WriteString("text", r.Text);
                    w.WriteString("mode", r.Mode.ToString());
                    w.WriteString("reason", r.Reason.ToString());
                    switch (r)
                    {
                        case CommandRoute c:
                            w.WriteString("normalized", c.Normalized);
                            w.WriteString("match", c.Match?.Id);
                            if (c.Match is { Exact: false })
                            {
                                w.WriteBoolean("exact", false);
                            }
                            break;
                        case DictationCommandRoute dc:
                            w.WriteString("match", dc.Match.Id);
                            break;
                        case ControlRoute ctl:
                            w.WriteString("action", ctl.Action.ToString());
                            break;
                        case SpellingRoute sp:
                            w.WriteString("action", sp.Action.ToString());
                            w.WriteString("characters", sp.Characters);
                            break;
                        case IgnoredRoute ig:
                            w.WriteString("detail", ig.Detail);
                            break;
                    }
                    if (r.SpeechEnd > TimeSpan.Zero)
                    {
                        // From the end of speech to the routing decision (what Layers 5 and 8 receive).
                        w.WriteNumber("route_latency", Seconds(r.Time - r.SpeechEnd));
                    }
                });
                break;
            case RoutingModeChanged m:
                Write("mode", m.Time, w =>
                {
                    w.WriteString("mode", m.Mode.ToString());
                    w.WriteString("policy", m.Policy.ToString());
                    w.WriteString("base", m.BaseMode.ToString());
                    w.WriteString("reason", m.Reason);
                });
                break;
            case FocusChanged fc:
                Write("focus", fc.Time, w =>
                {
                    w.WriteBoolean("text_input", fc.Focus.IsTextInput);
                    w.WriteBoolean("password", fc.Focus.IsPassword);
                    w.WriteString("app", fc.Focus.Application);
                    w.WriteString("control", fc.Focus.ControlType);
                    // Never the element's name or value: it can be private.
                });
                break;
            case PlanQueued pq:
                Write("plan_queued", pq.Time, w =>
                {
                    w.WriteNumber("plan", pq.PlanId);
                    w.WriteNumber("id", pq.UtteranceId);
                    w.WriteBoolean("preview", pq.Preview);
                    w.WriteStartArray("steps");
                    foreach (var step in pq.Steps)
                    {
                        w.WriteStartObject();
                        w.WriteString("kind", step.Kind.ToString());
                        w.WriteString("title", step.Title);
                        w.WriteString("command", step.CommandId);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                });
                break;
            case StepStarted ss:
                Write("step_started", ss.Time, w =>
                {
                    w.WriteNumber("plan", ss.PlanId);
                    w.WriteNumber("step", ss.Index);
                });
                break;
            case StepFinished sf:
                Write("step_finished", sf.Time, w =>
                {
                    w.WriteNumber("plan", sf.PlanId);
                    w.WriteNumber("step", sf.Index);
                    w.WriteString("status", sf.Status.ToString());
                    w.WriteString("message", sf.Message);
                });
                break;
            case PlanFinished pf:
                Write("plan_finished", pf.Time, w =>
                {
                    w.WriteNumber("plan", pf.PlanId);
                    w.WriteString("outcome", pf.Outcome.ToString());
                    w.WriteString("message", pf.Message);
                });
                break;
            case UserNotice n:
                Write("notice", n.Time, w =>
                {
                    w.WriteString("kind", n.Kind.ToString());
                    w.WriteString("text", n.Text);
                });
                break;
        }
    }

    private static double Seconds(TimeSpan t) => Math.Round(t.TotalSeconds, 4);

    public void Dispose()
    {
        lock (gate)
        {
            writer.Dispose();
            stream.Dispose();
        }
    }
}
