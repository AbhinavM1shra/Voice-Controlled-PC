using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// The vision lane (gesture control, 18 Dec 2026): everything --gesture runs, in one place. Made only with the flag:
/// without it nothing here exists (no thread, no camera, no model, no log). It never acts on the PC itself: gestures
/// and pointing become intents that Assistant.Voice publishes on Block 8, so Blocks 9 and 10 treat them like speech;
/// the lane only moves the cursor (head pointer, Step 4).
/// </summary>
public sealed partial class VisionLane : IAsyncDisposable
{
    private readonly GestureConfig _config;
    private readonly VisionLog _log;
    private readonly IClock _clock;
    private readonly Func<double?> _clockOffset;
    private readonly Action<string, bool> _say;
    // The lane's lines go to the console from a task of their own: the frame thread never waits on the console (a
    // paused or slow console window would stall the camera).
    private readonly System.Threading.Channels.Channel<(string Line, bool Warning, LaneNews? News)> _sayQueue =
        System.Threading.Channels.Channel.CreateUnbounded<(string, bool, LaneNews?)>(new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });
    private readonly Task _sayer;
    private readonly Lock _gate = new();
    private readonly CpuMeter _cpu = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _stats;
    private bool _ended;
    private LiveControls? _live;
    private Ticker? _mouse;
    private VisionEngine? _engine;
    /// <summary>The file with the calibration; null: the user's own.</summary>
    private readonly string? _profile;
    private LiveWindow? _window;
    private HeadPointerDriver? _head;
    private volatile IntentBus? _bus; // for the question open now (thumbs up and down)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, long> _acting = new();
    private readonly UserInputWatch _input;
    private Task _cameraSwitch = Task.CompletedTask;
    private readonly string _root;
    private readonly Assistant.Act.Platform.HostProgram? _host;

    /// <param name="say">A line for the user (the console and Block 11) and whether it is a warning.</param>
    /// <param name="clockOffset">The audio clock (word times) minus the app clock, ms; null when unknown.</param>
    /// <param name="root">The repository's top folder (the vision models are under it); the app's folder when null.</param>
    /// <param name="host">The program this runs in, when its own windows can be used by voice.</param>
    public VisionLane(GestureFlag flag, GestureConfig config, VisionLog log, IClock clock, Func<double?> clockOffset, Action<string, bool> say, string? root = null, Assistant.Act.Platform.HostProgram? host = null, string? profile = null)
    {
        _root = root ?? AppContext.BaseDirectory;
        _profile = profile;
        _host = host;
        Flag = flag;
        _choices = flag.Choices ?? new LaneChoices();
        _config = config;
        _input = new UserInputWatch(config.StuckKeyMs);
        _log = log;
        _clock = clock;
        _clockOffset = clockOffset;
        _say = (line, warning) => _sayQueue.Writer.TryWrite((line, warning, null));
        _sayer = Task.Run(async () =>
        {
            await foreach (var (line, warning, news) in _sayQueue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if (line.Length > 0) say(line, warning);
                    if (news is not null) News?.Invoke(news);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    // The console is gone (closing).
                }
            }
        });
        State = new VisionState(flag, config);
        Grammar = DeixisGrammar.Load();
        History = new PointerHistory(config.Deixis.HistoryS, config.Deixis.SampleHz);
    }

    /// <summary>
    /// A program that draws this in colours of its own; null: the console's look. It also shows what a gesture did and that the camera is on, so the lane
    /// draws neither the gesture's name nor the dot. Set it before <see cref="Start"/>; asked for each time something is drawn.
    /// </summary>
    public Func<LaneColors?>? Colors { get; set; }

    private void Tell(string gesture, string action) => _sayQueue.Writer.TryWrite(("", false, new LaneNews(LaneNewsKind.Gesture) { Gesture = gesture, Action = action }));

    /// <summary>What happened, for a program that says it in its own words. After the lane's own line about it, on one thread.</summary>
    public event Action<LaneNews>? News;

    /// <summary>A line as always, and the same for whoever shows it in another way.</summary>
    private void Say(string line, bool warning, LaneNews news) => _sayQueue.Writer.TryWrite((line, warning, news));

    /// <summary><see cref="Look"/> is another one. Raised on any thread, which must not be made to wait.</summary>
    public event Action<LaneLook>? LookChanged;

    /// <summary>What the camera and the gestures do now.</summary>
    public LaneLook Look { get; private set; }

    private volatile bool _twoPeople;

    /// <summary>Call it when something of it may have changed: it says so only when it has.</summary>
    private void LookAgain()
    {
        var camera = _engine?.IsCameraOpen == true;
        var gestures = camera && State.GesturesOn && (_faces is not null || _choices.Hands && _hands is not null);
        var click = !gestures || _faces is null && _blink is null ? "" : _choices.Allows(Gestures.Eyebrows) ? "Raise your eyebrows" : _choices.Allows(Gestures.BlinkTwice) ? "Blink twice" : "";
        if (click.Length == 0 && camera && State.DwellOn) click = "Hold still";
        var now = new LaneLook(camera, gestures, camera && _head is not null && _choices.Head && State.PointerOn, camera && _twoPeople, click, gestures && _choices.Hands && _hands is not null && _choices.Allows(Gestures.ThumbsUp) && _choices.Allows(Gestures.ThumbsDown));
        lock (_lookGate)
        {
            if (now == Look) return;
            Look = now;
            LookChanged?.Invoke(now);
        }
    }

    private readonly Lock _lookGate = new();
    private long _saidStuckMs = long.MinValue / 4;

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

    /// <summary>The camera, the models and the frame thread (null with --gesture=mouse and before <see cref="Start"/>).</summary>
    public VisionEngine? Engine => _engine;

    /// <summary>The head pointer (null with --gesture=mouse and before <see cref="Start"/>).</summary>
    public HeadPointerDriver? Head => _head;

    /// <summary>
    /// Puts a gesture's or a dwell's intent on Block 8 through the voice session (its worker, in order with speech):
    /// the intent and the console line; the result. Set by Assistant.Voice once the session exists.
    /// </summary>
    public Func<Intent, string, Task<ActionResult?>>? Publish { get; set; }

    /// <summary>The lines printed at start-up, under the other blocks'.</summary>
    public IReadOnlyList<string> StartLines()
    {
        var lines = new List<string>
        {
            $"  Vision lane ({Flag.Text}): {Describe()}; log {_log.Path} (numbers only).",
        };
        if (Flag.Camera) lines.Add($"  {VisionState.CameraNotice}");
        if (Flag.Window) lines.Add("  --gesture-window: a live view of the camera, bottom right (in memory only, hidden from screenshots; close it to hide it).");
        if (Flag.Record)
        {
            var what = Flag.Head ? "head angles, face and hand scores" : "hand scores and how many faces the face detector sees";
            lines.Add($"  --gesture-record: the gesture stream ({what}; numbers only, no images, no landmarks) goes to {VisionStreamWriter.DefaultPath(_root, _log.Session)}.");
        }
        lines.Add(Flag.Head
            ? $"  Vision commands: camera on/off, gestures on/off, pointer on/off, recenter, calibrate, dwell on/off; {_config.Hotkey}: the camera on and off."
            : $"  Vision commands: camera on/off, gestures on/off; {_config.Hotkey}: the camera on and off.");
        return lines;
    }

    private string Describe() => Flag.Mode switch
    {
        GestureMode.Mouse => "point with the mouse and say \"click this\"; no camera",
        GestureMode.Face => "camera, head pointer, face gestures and a double blink to click, point and speak; no hand gestures",
        GestureMode.Hands => "camera and hand gestures at the mouse pointer (no head pointer, no calibration, no face gestures); point with the mouse and speak",
        _ => "camera, head pointer, face gestures and a double blink to click, the hand gestures of --gesture=hands at the pointer, point and speak",
    };

    public void Start()
    {
        _log.Write(Session(VisionEvent.Start, null));
        _stats = Task.Run(() => StatsLoopAsync(_stop.Token));
        // Step 8: --gesture-record writes the numbers-only stream.
        StartRecording();
        // Step 2: the controls in front kept current, and the mouse sampled, for "click this".
        _live = new LiveControls(_clock, _config.Deixis.ControlsDebounceMs, _host, onDemand: PointsOnly);
        _mouse = new Ticker("Vision mouse samples", PointsOnly ? PointsOnlyHz : _config.Deixis.SampleHz, SampleMouse);
        // Step 3: the camera and the models (not with --gesture=mouse).
        if (!Flag.Camera) return;
        _engine = new VisionEngine(_config, Flag.Hands, _clock, _root, faceMesh: Flag.Head) { CameraChoice = CameraOf(_choices), HandsOn = _choices.Hands };
        _engine.HandInUse = HandInUse;
        _engine.Failed += message => _say(message, true);
        _engine.CameraChanged += LookAgain;
        // Step 4: the head pointer, the overlay and dwell clicks (not with --gesture=hands: the mouse is the pointer).
        if (Flag.Head)
        {
            _head = new HeadPointerDriver(_config, _clock, new ProfileStore(_profile), () => _live?.Controls ?? []) { PointerOn = State.PointerOn, Held = _guided, DwellOn = State.DwellOn, Colors = Colors };
            if (_choices.Steadiness is { } steadiness) _head.Steady(steadiness);
            _head.CalibrationEnded += HeadCalibrated;
            _head.Stuck += () =>
            {
                var now = _clock.NowMs;
                if (now - _saidStuckMs < 60_000) return;
                _saidStuckMs = now;
                Say("The pointer is at the edge. Look at the middle of the screen and say \"recenter\".", false, new LaneNews(LaneNewsKind.PointerStuck));
            };
            _head.DwellClicked += (target, heldMs) => _ = DwellClickAsync(target, heldMs);
            // Step 9: the head pointer moves as soon as the face is done, before the hand models.
            _engine.FaceObserved += _head.OnFrame;
        }
        // Step 5: face gestures, after the head pointer on each frame; Step 6: hand gestures with --gesture=all.
        if (Flag.Choices is not null) _switchedOff = new SwitchedOff(_config.Face.DoubleBlink, _config.Face);
        StartFaceGestures();
        StartHandGestures();
        _engine.Observed += OnGestureFrame;
        // --gesture-window: the live view for testing.
        if (Flag.Window)
        {
            _window = new LiveWindow();
            _engine.FrameShown = _window.PushFrame;
        }
        // Step 9: step-downs, Parakeet's slowdown, the idle camera.
        StartPerformance();
        if (State.CameraOn && !NoCamera) SwitchCamera(on: true, "start");
    }

    /// <summary>Opens or closes the camera off the caller's thread, one switch after another; a failure turns it off and says why.</summary>
    private void SwitchCamera(bool on, string why)
    {
        if (_engine is not { } engine) return;
        lock (_gate)
        {
            _cameraSwitch = _cameraSwitch.ContinueWith(async _ =>
            {
                try
                {
                    if (on)
                    {
                        await engine.StartAsync(_stop.Token).ConfigureAwait(false);
                        CameraOpened();
                        LookAgain();
                        if (engine.MissingCamera is { } missing) _say($"“{missing}” isn’t connected, so it uses the camera in front.", true);
                        FirstRunCalibration();
                    }
                    else
                    {
                        await engine.StopAsync().ConfigureAwait(false);
                        if (_gestureCalibration is not null) StopMeasuring("the camera went off");
                        MeasureEnded(MeasureProblem.NotThere);
                        _head?.CameraOff();
                        await ReleaseHeldButtonAsync().ConfigureAwait(false);
                    }
                    _log.Write(Session(VisionEvent.Change, on ? $"camera opened ({why})" : $"camera closed ({why})"));
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    lock (_gate) State.CameraFailed();
                    _log.Write(Session(VisionEvent.Change, "camera failed"));
                    var reason = e is UnauthorizedAccessException
                        ? "Windows does not let this app use the camera (Settings, Privacy and security, Camera)."
                        : e.Message.Split('\n')[0].Trim();
                    Say($"The camera is off: {reason} The mouse still points.", true, new LaneNews(LaneNewsKind.CameraFailed, reason));
                }
                catch (OperationCanceledException)
                {
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }


    /// <summary>
    /// One pointer sample: where the cursor is and the control there. Step 7: with the camera on, the cursor is the
    /// head's while it is where the head pointer put it and the pointer is on (the control is the one it snapped
    /// to); anywhere else the mouse moved it. "click this" then uses whichever moved last.
    /// </summary>
    private void SampleMouse()
    {
        if (Cursor.Position() is not { } at) return;
        if (_head is { } head && State.CameraOn && State.PointerOn && head.CursorAt == at)
        {
            History.Add(new PointerSample(_clock.NowMs, at.X, at.Y, PointerSource.Head, head.Target ?? _live?.At(at.X, at.Y)));
            return;
        }
        var now = _clock.NowMs;
        History.Add(new PointerSample(now, at.X, at.Y, PointerSource.Mouse, _live?.At(at.X, at.Y)));
        RecordMouse(now, at);
    }

    // ---- Step 2: point and speak ------------------------------------------------------------------

    /// <summary>In the app without the camera: it runs the whole day, only for "click this", so it does no more than that needs.</summary>
    private bool PointsOnly => Flag is { Choices: not null, Camera: false };

    /// <summary>A word lasts 200 ms or more, and the time before it counts too.</summary>
    private const double PointsOnlyHz = 20;

    /// <summary>A pointing phrase said alone ("click this", "scroll here"), or null.</summary>
    public DeicticRequest? MatchDeixis(SpeechResult speech) => _choices.Pointing ? Grammar.Match(speech) : null;

    private volatile LaneChoices _choices;

    /// <summary>
    /// The user has chosen something else, in the app. Everything counts at once, except for what needs models that were not
    /// loaded (<see cref="GestureFlag.Head"/>, <see cref="GestureFlag.Hands"/>): for that the lane has to start again. Any thread.
    /// </summary>
    public void Use(LaneChoices choices)
    {
        var before = _choices;
        _choices = choices;
        if (_engine is not { } engine) return;
        lock (_gate) State.Use(choices);
        LookAgain();
        if (_head is { } head)
        {
            (head.PointerOn, head.DwellOn) = (State.PointerOn, State.DwellOn);
            if (choices.Head && !before.Head) head.Recenter();
            if (choices.Steadiness is { } steadiness && steadiness != before.Steadiness) head.Steady(steadiness);
        }
        engine.HandsOn = choices.Hands;
        StartFaceGestures();
        StartHandGestures();
        if (choices with { Steadiness = before.Steadiness, On = before.On } != before || !IsSame(choices.On, before.On)) _log.Write(Session(VisionEvent.Change, "the user's choices"));
        if (choices.Camera == before.Camera) return;
        engine.CameraChoice = CameraOf(choices);
        if (!State.CameraOn) return;
        SwitchCamera(on: false, "another camera");
        SwitchCamera(on: true, "another camera");
    }

    private static bool IsSame(IReadOnlySet<string>? one, IReadOnlySet<string>? other) => one is null || other is null ? one == other : one.SetEquals(other);

    /// <summary>What the rest of voice control does, for the log: without it nobody can tell afterwards why nothing happened. Set by the engine.</summary>
    public Func<LaneSurroundings>? Around { get; set; }

    /// <summary>Something of <see cref="Around"/> is another one now. Not on a thread that must not wait: it writes to the log.</summary>
    /// <param name="why">"paused", "hands-free on".</param>
    public void AroundChanged(string why)
    {
        if (Flag.Camera) _log.Write(Session(VisionEvent.Change, why));
    }

    /// <summary>An engine that takes longer than this to answer is busy with something else, or no longer answers at all.</summary>
    internal TimeSpan LongestAnswer { get; init; } = TimeSpan.FromSeconds(10);

    private int _unanswered;

    /// <summary>
    /// What became of a gesture. Without an answer it is logged all the same, and the next one can go on: on 24 Dec 2026 nobody could tell from the log
    /// whether there had been gestures at all.
    /// </summary>
    private async Task<ActionResult?> AnswerOf(Task<ActionResult?> doing)
    {
        if (await Task.WhenAny(doing, Task.Delay(LongestAnswer)).ConfigureAwait(false) == doing)
        {
            Interlocked.Exchange(ref _unanswered, 0);
            return await doing.ConfigureAwait(false);
        }
        _ = doing.ContinueWith(t => t.Exception, TaskScheduler.Default); // nobody waits for it any more
        if (Interlocked.Exchange(ref _unanswered, 1) == 0) _log.Write(Session(VisionEvent.Change, "the engine does not answer to a gesture"));
        return null;
    }

    private JsonObject Settings()
    {
        var settings = VisionLog.Settings(_config);
        var around = Around?.Invoke();
        settings["now"] = new JsonObject
        {
            ["head"] = _choices.Head, ["face"] = _choices.Face, ["hands"] = _choices.Hands,
            ["gestures"] = _choices.On is { } on ? new JsonArray([.. on.Order(StringComparer.Ordinal).Select(g => (JsonNode)g)]) : null,
            ["measuring"] = _gestureCalibration is not null || _head?.Calibrating == true,
            ["other_hand"] = _engine?.HandChanges ?? 0,
            ["paused"] = around?.Paused, ["hands_free"] = around?.HandsFree, ["practice"] = around?.Practice,
        };
        return settings;
    }

    private CameraConfig CameraOf(LaneChoices choices) => choices.Camera is { Length: > 0 } name ? _config.Camera with { Name = name } : _config.Camera;

    /// <summary>What the user sees of the camera changed: the window with its picture was opened or closed. Any thread.</summary>
    public event Action? ShownChanged;

    /// <summary>The window with the camera's picture is open.</summary>
    public bool IsShown => _window is not null;

    /// <summary>Opens or closes the window with the camera's picture. Opened, it also turns the camera on. Any thread.</summary>
    public void Show(bool on)
    {
        if (_engine is not { } engine || on == IsShown) return;
        LiveWindow? closes = null;
        lock (_gate)
        {
            if (on)
            {
                var window = new LiveWindow();
                window.Closed += () => Task.Run(() => Show(false));
                _window = window;
                engine.FrameShown = window.PushFrame;
            }
            else
            {
                engine.FrameShown = null;
                (closes, _window) = (_window, null);
            }
        }
        closes?.Dispose();
        ShownChanged?.Invoke();
        if (on && !State.CameraOn) Command(VisionCommand.CameraOn, "shown in the app");
    }

    /// <summary>"Set up again" in the app: calibrates, and turns the camera on for it when it is off. Any thread.</summary>
    public void SetUp()
    {
        if (State.CameraOn || !Flag.Head)
        {
            Command(VisionCommand.Calibrate, "set up again");
            return;
        }
        _calibrateWhenOpen = true;
        Command(VisionCommand.CameraOn, "set up again");
    }

    private volatile bool _calibrateWhenOpen;

    /// <summary>What this command would turn off is on now: only then words that are nearly right count as the command. Any thread.</summary>
    public bool IsOn(VisionCommand off)
    {
        lock (_gate) return State.IsOn(off);
    }

    /// <summary>
    /// The phrases that the speech model should know now, besides those of the commands: until 24 Dec 2026 it was not given them, and heard
    /// "pointer of" for "pointer off". The camera's words when it is there to be used, the pointing ones ("click this") when pointing is on.
    /// <para>Not the ones with "on": given "pointer on", it hears "pointer on" for "pointer off" (17 of 112 sentences by the voices of Windows). Without
    /// them it is right as often for "on" as before, and more often for the rest.</para>
    /// </summary>
    public IEnumerable<string> PhrasesToHear(VisionPhrases phrases) =>
        (Flag.Camera ? phrases.Commands.Keys.Where(p => !p.Split(' ').Contains("on")) : []).Concat(_choices.Pointing ? Grammar.Phrases() : []);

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
            if (PointsOnly && _live is { } read)
            {
                // The controls were read when the user began to speak, and not before.
                read.WaitForRead(TimeSpan.FromMilliseconds(800));
                samples = [.. samples.Select(s => s with { Control = read.At(s.X, s.Y) })];
            }
            outcomes.Add(DeixisResolver.Resolve(word, samples, _config.Deixis, _live is null ? null : _live.IsVisible, PointsOnly || _live is not { } live ? null : () =>
            {
                live.Changed();
                live.WaitForRead(TimeSpan.FromMilliseconds(800));
                return live.At;
            }));
        }
        return DeixisPlanner.Plan(request, outcomes, speech, snapshot, nextId, _clock.NowMs, _config.Deixis.MinShare,
            _live is null ? null : _live.WindowUnder);
    }

    /// <summary>
    /// The pointer whose samples a window uses: with --gesture=mouse always the mouse; with the camera, whichever of
    /// the head and the mouse had moved last by the window's end (Step 7). The vision.deixis line logs it.
    /// </summary>
    private PointerSource? SourceFor(long from, long to) => Flag.Camera ? History.MovedLast(to) ?? PointerSource.Mouse : PointerSource.Mouse;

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
        LookAgain();
        _say(reply.Say, reply.Warning);
        if (reply.Changed && command is VisionCommand.CameraOn or VisionCommand.CameraOff) SwitchCamera(command == VisionCommand.CameraOn, why);
        if (_head is { } head && !reply.Warning)
        {
            switch (command)
            {
                case VisionCommand.PointerOn when reply.Changed:
                    head.PointerOn = true;
                    head.Recenter();
                    break;
                case VisionCommand.PointerOff when reply.Changed:
                    head.PointerOn = false;
                    break;
                case VisionCommand.Recenter:
                    head.Recenter();
                    break;
                case VisionCommand.Calibrate when !_choices.Head:
                    CalibrateGestures(); // the head moves nothing, so only the face is of interest
                    break;
                case VisionCommand.Calibrate:
                    // Asked for again while the face is measured: it begins with the head once more, and not after that.
                    if (_gestureCalibration is not null) StopMeasuring("asked for again");
                    head.Calibrate();
                    break;
                case VisionCommand.DwellOn or VisionCommand.DwellOff:
                    head.DwellOn = State.DwellOn;
                    break;
            }
        }
        return reply;
    }

    /// <summary>
    /// The first run (no saved profile): calibration starts as soon as the camera is open, once a session (Step 4).
    /// Said as "calibrate" would say it; a failed one leaves the default ranges and "calibrate" to try again.
    /// </summary>
    private void FirstRunCalibration()
    {
        if (_calibrateWhenOpen)
        {
            _calibrateWhenOpen = false;
            _firstRunAsked = true;
            Command(VisionCommand.Calibrate, "set up again");
            return;
        }
        // Face gestures alone work without it.
        if (_firstRunAsked || !_choices.Head || _head is not { FirstRun: true, Calibrating: false } head) return;
        _firstRunAsked = true;
        _log.Write(Session(VisionEvent.Change, "first run: calibrate"));
        _say("First run: " + State.Apply(VisionCommand.Calibrate).Say, false);
        head.Calibrate();
    }

    private bool _firstRunAsked;

    /// <summary>For tests: everything is there, but the camera is never opened. They give the pictures' results themselves (<see cref="Feed"/>).</summary>
    internal bool NoCamera { get; init; }

    /// <summary>For tests: one frame's result, as the camera's thread gives it.</summary>
    internal void Feed(FrameResult result)
    {
        if (!State.PointerOn || _guided) _head?.OnFrame(result); // the real pointer stays where it is
        OnGestureFrame(result);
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
        _bus = bus;
        var mine = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        bus.IntentPublished += intent =>
        {
            // Step 4: while Block 10 acts, the cursor is Block 10's (the head leaves it alone).
            _acting[intent.IntentId] = _clock.NowMs;
            Freeze();
            if (intent.Source is not (IntentSource.SpeechPointer or IntentSource.VisionGesture)) return;
            mine[intent.IntentId] = true;
            _log.Write(intent);
        };
        bus.ResultPublished += result =>
        {
            _acting.TryRemove(result.IntentId, out _);
            _input.Acted(_clock.NowMs);
            Freeze();
            if (!mine.ContainsKey(result.IntentId)) return;
            if (result.Status != ActionStatus.NeedsConfirm) mine.TryRemove(result.IntentId, out _);
            _log.Write(result);
        };
    }

    /// <summary>The head pointer is frozen while an intent is between Block 8 and its result (at most 5 s).</summary>
    private void Freeze()
    {
        var now = _clock.NowMs;
        foreach (var (id, since) in _acting)
        {
            if (now - since > 5000) _acting.TryRemove(id, out _);
        }
        if (_head is { } head) head.Frozen = !_acting.IsEmpty;
    }

    /// <summary>A dwell click: click_point at the target's centre, source vision.gesture, through the session; and its vision.gesture line.</summary>
    private async Task DwellClickAsync(ControlRef target, int heldMs)
    {
        if (_guided || Publish is not { } publish) return;
        _head?.ShowLabel("Click");
        var now = _clock.NowMs;
        var intent = GestureIntents.Click("dwell", target.Centre, target, "left", 1, 0.95, now - heldMs, now);
        ActionResult? result = null;
        try
        {
            result = await AnswerOf(publish(intent, $"dwell click on {ControlKinds.Describe(target)}")).ConfigureAwait(false);
            if (result?.Status == ActionStatus.Done) Tell("dwell", "click");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _say($"The dwell click did not go through: {e.Message}", true);
        }
        _log.Write(new VisionGesture
        {
            TMs = _clock.NowMs,
            Session = _log.Session,
            Gesture = "dwell",
            Peak = 1,
            HeldMs = heldMs,
            Outcome = GestureOutcome.Fired,
            Reason = null,
            Action = "click_point",
            IntentId = result?.IntentId,
        });
    }

    private EngineStats? _lastStats;
    private double _lastCpu;
    private (double? P50, double? P95) _lastCursor;

    /// <summary>The console's "vision" command: the camera, frames a second, each model's device and time, CPU, the face now.</summary>
    public IReadOnlyList<string> StatusLines()
    {
        var lines = new List<string>();
        var period = string.Create(CultureInfo.InvariantCulture, $"last {_config.StatsEveryS:0.#} s");
        if (_engine is null)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  Vision ({Flag.Text}): no camera; the mouse points ({History.Count} samples kept). CPU {_lastCpu:0.0}% ({period})."));
            return lines;
        }
        var camera = _engine.Camera is { } c ? string.Create(CultureInfo.InvariantCulture, $"{c.Name}, {c.Mode} {c.Width}x{c.Height} at {c.Fps:0.#} fps") : State.CameraOn ? "opening" : "off";
        var stats = _lastStats;
        lines.Add($"  Vision ({Flag.Text}): camera {(State.CameraOn ? "on" : "off")} ({camera}); " +
            (stats is null ? "no numbers yet" : string.Create(CultureInfo.InvariantCulture, $"{stats.Fps:0.0} frames a second, {stats.Dropped} dropped")) + string.Create(CultureInfo.InvariantCulture, $"; CPU {_lastCpu:0.0}% ({period})."));
        var devices = _engine.Devices;
        if (devices.Count == 0)
        {
            lines.Add("  Models: not loaded yet.");
        }
        else
        {
            var times = stats?.MsPerModel ?? [];
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  Models (loaded in {_engine.ModelLoadMs / 1000.0:0.0} s; OpenVINO devices here: {string.Join(", ", _engine.Available)}): ") +
                string.Join(", ", devices.Select(d => $"{d.Key} {d.Value}" + (times.TryGetValue(d.Key, out var ms) ? string.Create(CultureInfo.InvariantCulture, $" {ms:0.00} ms") : ""))));
        }
        if (stats?.FrameToResultP50Ms is { } p50)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  Frame to result: p50 {p50:0} ms, p95 {stats.FrameToResultP95Ms:0} ms") +
                (_lastCursor.P50 is { } c50 ? string.Create(CultureInfo.InvariantCulture, $"; frame to cursor: p50 {c50:0} ms, p95 {_lastCursor.P95:0} ms") : "") +
                (stats.CameraDelayP50Ms is { } d50 ? string.Create(CultureInfo.InvariantCulture, $"; of which the camera's own delay p50 {d50:0} ms, p95 {stats.CameraDelayP95Ms:0} ms.") : "."));
        }
        if (stats?.WorkP95Ms is { } work)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  Frame thread: {work:0.0} ms a frame (p95), longest {stats.WorkMaxMs:0} ms; longest wait between frames {stats.LongestGapMs:0} ms (33 ms at 30 fps)."));
        if (FaceStatusLine() is { } faceLine) lines.Add(faceLine);
        if (PerformanceStatusLine() is { } performanceLine) lines.Add(performanceLine);
        if (HandStatusLine() is { } handLine) lines.Add(handLine);
        if (_head is { } head)
        {
            lines.Add($"  Pointer: {(State.PointerOn ? "on" : "paused")}, {_config.Pointer.Mode}, {(head.Calibrated ? "calibrated" : "not calibrated (say \"calibrate\")")}" +
                (head.Point is { } at ? $", at {at.X},{at.Y}" : "") + (head.Target is { } t ? $", on {ControlKinds.Describe(t)}" : "") +
                $"; dwell {(State.DwellOn ? "on" : "off")}.");
        }
        var last = _engine.Last;
        if (last?.Face is { } face)
        {
            var shapes = new[] { "browInnerUp", "browOuterUpLeft", "browOuterUpRight", "mouthLeft", "mouthRight", "jawOpen", "mouthSmileLeft", "mouthSmileRight" };
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  Face: presence {face.Presence:0.00}, {face.Faces} in view; yaw {face.Pose.Yaw:0}, pitch {face.Pose.Pitch:0}, roll {face.Pose.Roll:0} ") +
                string.Create(CultureInfo.InvariantCulture, $"(turned {face.Pose.Turned:0}); ") + string.Join(", ", shapes.Select(n => string.Create(CultureInfo.InvariantCulture, $"{n} {face.Blendshape(n):0.00}"))));
        }
        else if (last?.FacesSeen is { } seen && State.CameraOn)
        {
            // --gesture=hands: the face detector alone, every hands.face_check_ms.
            lines.Add(seen > 0 ? $"  Face: {seen} in view (face detector only: no head pointer, no face gestures)."
                : _config.Hands.NeedFace ? "  Face: none in view: hand gestures wait for one." : "  Face: none in view (hand gestures do not need one).");
        }
        else if (State.CameraOn)
        {
            lines.Add("  Face: none in view.");
        }
        if (Flag.Hands)
        {
            lines.Add(last?.Hand is { } hand
                ? string.Create(CultureInfo.InvariantCulture, $"  Hand: presence {hand.Presence:0.00}, {hand.Gesture} {hand.GestureScore:0.00}, pinch {hand.Pinch:0.00}.")
                : "  Hand: none in view.");
        }
        return lines;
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
        Camera = _engine?.Camera,
        Devices = new Dictionary<string, string>(_engine?.Devices ?? new Dictionary<string, string>()),
        Settings = Settings(),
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
                var engine = _engine?.TakeStats();
                var cursor = _head?.TakeLatency() ?? (null, null);
                var jitter = _head?.TakeJitter();
                if (jitter is not null) _lastJitter = jitter;
                _lastCursor = cursor;
                PerformancePeriod(engine);
                _lastStats = engine;
                _lastCpu = _cpu.Sample();
                _log.Write(new VisionStats
                {
                    TMs = _clock.NowMs,
                    Session = _log.Session,
                    Fps = engine?.Fps ?? 0,
                    Frames = (int)(engine?.Frames ?? 0),
                    Dropped = (int)(engine?.Dropped ?? 0),
                    MsPerModel = engine?.MsPerModel ?? new Dictionary<string, double>(),
                    CpuPercent = Math.Round(_lastCpu, 1),
                    FrameToCursorP50Ms = cursor.P50,
                    FrameToCursorP95Ms = cursor.P95,
                    StepDown = StepDownLevel,
                    JitterPx = jitter,
                    DecodeSlowdownMs = _decodes?.Slowdown(),
                    Skipped = engine is null ? null : (int)engine.Skipped,
                    CameraDelayP50Ms = engine?.CameraDelayP50Ms,
                    CameraDelayP95Ms = engine?.CameraDelayP95Ms,
                    FrameWorkP95Ms = engine?.WorkP95Ms,
                    FrameWorkMaxMs = engine?.WorkMaxMs,
                    LongestGapMs = engine?.LongestGapMs,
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
        Task pending;
        lock (_gate) pending = _cameraSwitch;
        await pending.ConfigureAwait(false);
        if (_engine is not null) await _engine.DisposeAsync().ConfigureAwait(false);
        _window?.Dispose();
        _mouse?.Dispose();
        _live?.Dispose();
        _head?.Dispose();
        _stream?.Dispose();
        _log.Write(Session(VisionEvent.End, null));
        _log.Dispose();
        _sayQueue.Writer.TryComplete();
        try
        {
            await _sayer.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A console that does not take the last lines does not hold up the exit.
        }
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
