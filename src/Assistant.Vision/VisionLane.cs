using System.Diagnostics;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// The vision lane (gesture control, 18 Dec 2026): everything --gesture runs, in one place. Made only with the flag:
/// without it nothing here exists (no thread, no camera, no model, no log). It never acts on the PC itself: gestures
/// and pointing become intents that Assistant.Voice publishes on Block 8, so Blocks 9 and 10 treat them like speech;
/// the lane only moves the cursor (head pointer, Step 4).
/// </summary>
public sealed class VisionLane : IAsyncDisposable
{
    private readonly GestureConfig _config;
    private readonly VisionLog _log;
    private readonly IClock _clock;
    private readonly Func<double?> _clockOffset;
    private readonly Action<string, bool> _say;
    private readonly Lock _gate = new();
    private readonly CpuMeter _cpu = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _stats;
    private bool _ended;
    private LiveControls? _live;
    private Ticker? _mouse;

    /// <param name="say">A line for the user (the console and Block 11) and whether it is a warning.</param>
    /// <param name="clockOffset">The audio clock (word times) minus the app clock, ms; null when unknown.</param>
    public VisionLane(GestureFlag flag, GestureConfig config, VisionLog log, IClock clock, Func<double?> clockOffset, Action<string, bool> say)
    {
        Flag = flag;
        _config = config;
        _log = log;
        _clock = clock;
        _clockOffset = clockOffset;
        _say = say;
        State = new VisionState(flag, config);
        Grammar = DeixisGrammar.Load();
        History = new PointerHistory(config.Deixis.HistoryS, config.Deixis.SampleHz);
    }

    /// <summary>The pointing phrases (data/gestures.yaml deixis:).</summary>
    public DeixisGrammar Grammar { get; }

    /// <summary>The last seconds of pointer samples (the mouse; the head pointer from Step 4).</summary>
    public PointerHistory History { get; }

    /// <summary>The window in front's controls, kept current (null before <see cref="Start"/>).</summary>
    public LiveControls? Live => _live;

    public GestureFlag Flag { get; }

    public GestureConfig Config => _config;

    public VisionState State { get; }

    public VisionLog Log => _log;

    /// <summary>The lines printed at start-up, under the other blocks'.</summary>
    public IReadOnlyList<string> StartLines()
    {
        var lines = new List<string>
        {
            $"  Vision lane ({Flag.Text}): {Describe()}; log {_log.Path} (numbers only).",
        };
        if (Flag.Camera) lines.Add($"  {VisionState.CameraNotice}");
        if (Flag.Record) lines.Add("  --gesture-record: the gesture stream (head pose, face and hand scores; numbers, no images) is written too.");
        lines.Add($"  Vision commands: camera on/off, gestures on/off, pointer on/off, recenter, calibrate, dwell on/off; {_config.Hotkey}: the camera on and off.");
        return lines;
    }

    private string Describe() => Flag.Mode switch
    {
        GestureMode.Mouse => "point with the mouse and say \"click this\"; no camera",
        GestureMode.Face => "camera, head pointer, face gestures, point and speak",
        _ => "camera, head pointer, face and hand gestures, point and speak",
    };

    public void Start()
    {
        _log.Write(Session(VisionEvent.Start, null));
        _stats = Task.Run(() => StatsLoopAsync(_stop.Token));
        // Step 2: the controls in front kept current, and the mouse sampled, for "click this".
        _live = new LiveControls(_clock, _config.Deixis.ControlsDebounceMs);
        _mouse = new Ticker("Vision mouse samples", _config.Deixis.SampleHz, SampleMouse);
    }

    private (int X, int Y)? _lastMouse;

    /// <summary>One mouse sample: where the cursor is and the control under it.</summary>
    private void SampleMouse()
    {
        if (Cursor.Position() is not { } at) return;
        // Step 4 moves the cursor too: those moves are the head's, not the mouse's.
        if (HeadMovedCursorTo is { } head && head == at && _lastMouse != at) { _lastMouse = at; return; }
        _lastMouse = at;
        History.Add(new PointerSample(_clock.NowMs, at.X, at.Y, PointerSource.Mouse, _live?.At(at.X, at.Y)));
    }

    /// <summary>Where the head pointer last put the cursor (Step 4), so its moves are not taken for the mouse's.</summary>
    public (int X, int Y)? HeadMovedCursorTo { get; set; }

    // ---- Step 2: point and speak ------------------------------------------------------------------

    /// <summary>A pointing phrase said alone ("click this", "scroll here"), or null.</summary>
    public DeicticRequest? MatchDeixis(SpeechResult speech) => Grammar.Match(speech);

    /// <summary>
    /// Resolves each pointing word from the pointer samples around it and plans the intents, against the utterance's
    /// own snapshot. Runs on the voice session's worker, after the words were heard, so the samples are all in.
    /// </summary>
    public DeixisPlan PlanDeixis(DeicticRequest request, SpeechResult speech, ScreenSnapshot snapshot, Func<int> nextId)
    {
        var outcomes = new List<DeixisOutcome>();
        foreach (var word in request.Words)
        {
            var (from, to) = DeixisResolver.Window(word, _config.Deixis);
            var samples = History.Between(from, to, SourceFor(from, to));
            outcomes.Add(DeixisResolver.Resolve(word, samples, _config.Deixis, _live is null ? null : _live.IsVisible));
        }
        return DeixisPlanner.Plan(request, outcomes, speech, snapshot, nextId, _clock.NowMs, _config.Deixis.MinShare,
            _live is null ? null : _live.WindowUnder);
    }

    /// <summary>The pointer whose samples a window uses: with --gesture=mouse always the mouse (Step 7 adds the head).</summary>
    private PointerSource? SourceFor(long from, long to) => Flag.Camera ? null : PointerSource.Mouse;

    /// <summary>One vision.deixis line per pointing word, with the intent it made (the first, for a drag).</summary>
    public void LogDeixis(DeixisPlan plan, int utteranceId, int? intentId)
    {
        foreach (var (word, outcome) in plan.Outcomes)
            _log.Write(DeixisPlanner.LogLine(_log.Session, utteranceId, word, outcome, _clock.NowMs, intentId));
    }

    /// <summary>A vision voice command (said with --gesture): applied, logged when it changed something, said.</summary>
    public VisionReply Command(VisionCommand command, string why)
    {
        VisionReply reply;
        lock (_gate) reply = State.Apply(command);
        if (reply.Changed) _log.Write(Session(VisionEvent.Change, why));
        _say(reply.Say, reply.Warning);
        return reply;
    }

    /// <summary>The camera hotkey: camera on when off, off when on.</summary>
    public VisionReply HotkeyPressed() =>
        Command(State.CameraOn ? VisionCommand.CameraOff : VisionCommand.CameraOn, "hotkey");

    /// <summary>
    /// Block 8's intents and results with the lane's sources (speech+pointer, vision.gesture) go to the vision log
    /// too, as they go to the other logs. Observers run on Block 8's and Block 10's threads; the log is locked.
    /// </summary>
    public void Watch(IntentBus bus)
    {
        var mine = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        bus.IntentPublished += intent =>
        {
            if (intent.Source is not (IntentSource.SpeechPointer or IntentSource.VisionGesture)) return;
            mine[intent.IntentId] = true;
            _log.Write(intent);
        };
        bus.ResultPublished += result =>
        {
            if (!mine.ContainsKey(result.IntentId)) return;
            if (result.Status != ActionStatus.NeedsConfirm) mine.TryRemove(result.IntentId, out _);
            _log.Write(result);
        };
    }

    private VisionSession Session(VisionEvent what, string? why) => new()
    {
        TMs = _clock.NowMs,
        Session = _log.Session,
        Event = what,
        Time = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
        Flag = Flag.Wire,
        Record = Flag.Record,
        CameraOn = State.CameraOn,
        GesturesOn = State.GesturesOn,
        PointerOn = State.PointerOn,
        DwellOn = State.DwellOn,
        Camera = null,
        Devices = new Dictionary<string, string>(),
        Settings = VisionLog.Settings(_config),
        ClockOffsetMs = _clockOffset(),
        Why = why,
    };

    private async Task StatsLoopAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_config.StatsEveryS));
        try
        {
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                _log.Write(new VisionStats
                {
                    TMs = _clock.NowMs,
                    Session = _log.Session,
                    Fps = 0,
                    Frames = 0,
                    Dropped = 0,
                    MsPerModel = new Dictionary<string, double>(),
                    CpuPercent = Math.Round(_cpu.Sample(), 1),
                    FrameToCursorP50Ms = null,
                    FrameToCursorP95Ms = null,
                    StepDown = 0,
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_ended) return;
            _ended = true;
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_stats is not null) await _stats.ConfigureAwait(false);
        _mouse?.Dispose();
        _live?.Dispose();
        _log.Write(Session(VisionEvent.End, null));
        _log.Dispose();
        _stop.Dispose();
    }
}

/// <summary>This process's CPU since the last sample, as a percent of the whole machine.</summary>
public sealed class CpuMeter
{
    private readonly Process _self = Process.GetCurrentProcess();
    private TimeSpan _lastCpu;
    private long _lastTicks;

    public CpuMeter()
    {
        _lastCpu = _self.TotalProcessorTime;
        _lastTicks = Stopwatch.GetTimestamp();
    }

    public double Sample()
    {
        _self.Refresh();
        var cpu = _self.TotalProcessorTime;
        var ticks = Stopwatch.GetTimestamp();
        var wall = Stopwatch.GetElapsedTime(_lastTicks, ticks);
        var used = cpu - _lastCpu;
        _lastCpu = cpu;
        _lastTicks = ticks;
        return wall.TotalMilliseconds <= 0 ? 0 : 100.0 * used.TotalMilliseconds / (wall.TotalMilliseconds * Environment.ProcessorCount);
    }
}
