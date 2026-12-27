using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;

namespace Assistant.Voice;

/// <summary>Where an engine is in its one life.</summary>
public enum EngineState
{
    NotStarted,
    Starting,
    /// <summary>It listens.</summary>
    Ready,
    Stopping,
    Stopped,
    /// <summary>The start did not work; <see cref="VoiceEngine.Problem"/> says why. Everything it had started is stopped again.</summary>
    Failed,
}

public enum EngineProblemKind
{
    /// <summary>A speech model is missing or damaged.</summary>
    MissingModels,
    /// <summary>A file in the data folder can't be read.</summary>
    BrokenSettings,
    /// <summary>Windows gives no sound: no microphone, or it is blocked. The engine runs on and tries again every few seconds.</summary>
    NoMicrophone,
    /// <summary>It ran, and something in it has ended with an error. It says it is <see cref="EngineState.Ready"/>, but only a new engine helps.</summary>
    Stopped,
    Other,
}

/// <summary>What is wrong, for the user to read.</summary>
/// <param name="Text">In plain words, with what to do about it when that is known.</param>
public sealed record EngineProblem(EngineProblemKind Kind, string Text);

/// <summary>Something that can be said, and what it does when the words don't tell.</summary>
public sealed record Sayable(string Words, string Note);

/// <summary>Things to say that belong together.</summary>
public sealed record SayableGroup(string Title, IReadOnlyList<Sayable> Items);

/// <summary>The main window of the program an engine runs in. The program may hide it; the engine never does.</summary>
/// <param name="Name">What people call the program: "open &lt;name&gt;" shows the window.</param>
/// <param name="Show">Called when that is said, from any thread, which must not be made to wait. It shows the window in front of the others.</param>
/// <param name="Read">
/// Reads one of the program's windows, by its handle: the window, with everything in it. Called on one of the engine's threads,
/// each time the engine reads the screen. Null, or an answer of null: the engine uses UI Automation, which takes longer.
/// </param>
public sealed record HostWindow(string Name, Action Show, Func<nint, WindowControl?>? Read = null)
{
    /// <summary>
    /// Called when the user has said "quit &lt;name&gt;" and then yes, from any thread, which must not be made to wait. It quits as from the program's own
    /// menu, and stops this engine. Null: the user is told that it can't be done by voice.
    /// </summary>
    public Action? Quit { get; init; }
}

/// <summary>What can be done with a <see cref="WindowControl"/>: UI Automation's patterns.</summary>
[Flags]
public enum WindowPatterns
{
    None = 0,
    Invoke = 1,
    Toggle = 2,
    ExpandCollapse = 4,
    Value = 8,
    Scroll = 16,
    SelectionItem = 32,
    Window = 64,
    RangeValue = 128,
}

/// <summary>One control in a window of the program, as UI Automation would describe it.</summary>
/// <param name="ControlType">UI Automation's name for its kind: "Button".</param>
/// <param name="Rect">On the screen, in pixels: x, y, width, height.</param>
public sealed record WindowControl(string Name, string ControlType, string AutomationId, (int X, int Y, int Width, int Height) Rect, WindowPatterns Patterns, bool IsEnabled, bool IsOffscreen, bool IsPassword,
    IReadOnlyList<WindowControl> Children)
{
    public bool? Toggled { get; init; }
    public bool? Expanded { get; init; }
    public bool? Selected { get; init; }
    public double? Range { get; init; }
    public string? Value { get; init; }
}

/// <summary>How a program wants what the engine draws over other apps: the numbers, the grid, the line around what the head points at and the ring for holding still.</summary>
/// <param name="Line">Lines, and behind a number, as 0xAARRGGBB.</param>
/// <param name="Halo">Around a line.</param>
/// <param name="OnLine">The number.</param>
/// <param name="NumberFont">A .ttf file with the font for it.</param>
public sealed record HostOverlay(uint Line, uint Halo, uint OnLine, byte[]? NumberFont);

/// <summary>What an engine gets from the program it runs in.</summary>
public sealed record EngineHost
{
    /// <summary>
    /// Every line the voice console prints. Called from any thread, one line at a time, and what runs waits for it: so it must
    /// not wait for a thread that may be calling the engine.
    /// </summary>
    public required Action<string> Print { get; init; }

    /// <summary>What the user has added and taught, for a program that shows it or that makes more than one engine; null: the engine makes its own.</summary>
    public UserFiles? Files { get; init; }

    /// <summary>What was dictated, for a program that shows it; null: nobody does, as in the console.</summary>
    public DictatedText? Dictated { get; init; }

    /// <summary>The program's own window, for a program that has one: then it can be used by voice like any other app's.</summary>
    public HostWindow? Window { get; init; }

    /// <summary>The program's own status bar; null: the engine opens the partner's, as in the console.</summary>
    public IHostBar? Bar { get; init; }

    /// <summary>For tests that act in one program only (<see cref="VoiceOptions.OnlyIn"/>): why nothing is done any more. Called once, from any thread.</summary>
    public Action<string>? FenceBroke { get; init; }

    /// <summary>How that looks now: asked each time something is drawn, on a thread of its own; null: as in the console.</summary>
    public Func<HostOverlay?>? Overlay { get; init; }

    /// <summary>The window this program's console runs in (<see cref="OwnConsole.Capture"/>, read before anything slow); null: there is no console.</summary>
    public OwnConsole.Snapshot? Console { get; init; }
}

/// <summary>
/// The full pipeline on the real desktop, for any program to start and stop: the partner's Blocks 1-4 (microphone, VAD,
/// Parakeet) -> Part 2 (Blocks 5, 6, 6b, 7) -> Block 9 -> Block 10, with the status bar. What it runs is in
/// <see cref="EngineParts"/>; this is its life: it starts once, and stops everything it started, also when the start fails
/// half-way or is cancelled. To start again, make a new one. One at a time: the talk key, the bar and the model server's port
/// are there once.
/// </summary>
public sealed class VoiceEngine : IAsyncDisposable, IBarOwner
{
    private readonly EngineHost _host;
    private readonly Func<VoiceOptions, StopList, CancellationToken, Task<EngineParts?>> _begin;
    private readonly StopList _started;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Lock _gate = new();
    private readonly Lock _printGate = new();
    private VoiceOptions _options;
    private bool _longerRequests = true;
    private bool _barWanted = true;
    private bool _sounds = true;
    private IBarKeeper? _bar;
    private bool _stopAsked;
    private EngineParts? _parts;
    private Task _start = Task.CompletedTask;
    private Task _stop = Task.CompletedTask;

    public VoiceEngine(VoiceOptions options, EngineHost host) : this(options, host, null) { }

    /// <param name="begin">Tests: what to start instead of the real parts.</param>
    internal VoiceEngine(VoiceOptions options, EngineHost host, Func<VoiceOptions, StopList, CancellationToken, Task<EngineParts?>>? begin)
    {
        _gestures = options.Gestures;
        _options = options.Gestures is { } gestures ? options with { Gesture = options.Gesture with { Choices = gestures.ForTheLane } } : options;
        HandsFree = options.HandsFree;
        _host = host;
        _started = new StopList(Print);
        _begin = begin ?? (async (o, started, stop) => await EngineParts.StartAsync(this, o, host.Console, started, stop).ConfigureAwait(false));
    }

    public EngineState State { get; private set; }

    /// <summary>
    /// Why the start failed. Also set while the engine is <see cref="EngineState.Ready"/> and gets no sound
    /// (<see cref="EngineProblemKind.NoMicrophone"/>), until it does.
    /// </summary>
    public EngineProblem? Problem { get; private set; }

    /// <summary>It sleeps: "go to sleep" was said, and it only listens for "wake up".</summary>
    public bool Paused { get; private set; }

    /// <summary>
    /// It listens without the talk key, also when a double tap of that key turned it on. Not while a smile opens the microphone for
    /// one utterance.
    /// </summary>
    public bool HandsFree { get; private set; }

    /// <summary>
    /// The user is speaking, or something that was said is being worked out, done or asked about. To stop and start again without
    /// cutting that off, wait until this is false.
    /// </summary>
    public bool IsBusy => _parts?.Session.IsBusy ?? false;

    /// <summary>The status bar is on the screen.</summary>
    public bool BarShown => _bar is { IsShown: true };

    /// <summary>The talk key as people write it: "Right Shift". The console and the bar have the option's name, "RightShift".</summary>
    public string TalkKeyName => Regex.Replace(VoicePcSpeechSource.DescribeTalkKey(_options.TalkKey), "(?<=[a-z])(?=[A-Z])", " ");

    /// <summary><see cref="State"/>, <see cref="Problem"/>, <see cref="Paused"/>, <see cref="HandsFree"/> or <see cref="BarShown"/> changed. Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// The user closed the bar with its close button. The engine runs on: the host decides what it means. <see cref="ShowBar"/>
    /// opens another one, and a question does so by itself. Raised on any thread.
    /// </summary>
    public event Action? BarClosed;

    /// <summary>
    /// Starts everything, away from the caller's thread; done when it listens. A start that does not work throws what went
    /// wrong, and <see cref="Problem"/> says it in plain words. A cancelled one throws <see cref="OperationCanceledException"/>
    /// and ends as <see cref="EngineState.Stopped"/>; the speech model can't be stopped while it loads, so that can take a few
    /// seconds. Either way everything is stopped again when this returns.
    /// </summary>
    public Task StartAsync(CancellationToken stop = default)
    {
        lock (_gate)
        {
            if (State != EngineState.NotStarted) throw new InvalidOperationException("An engine starts once. Make a new one to start again.");
            State = EngineState.Starting;
            _start = Task.Run(() => RunStartAsync(stop), CancellationToken.None);
        }
        Changed?.Invoke();
        return _start;
    }

    private async Task RunStartAsync(CancellationToken caller)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(caller, _cancel.Token);
        var problem = (EngineProblem?)null;
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            VoiceOptions with;
            lock (_gate) with = _options;
            var parts = await _begin(with, _started, stop.Token).ConfigureAwait(false);
            bool handsFree;
            lock (_gate)
            {
                // Under the lock: a stop asked for now either ends this start, or finds a running engine.
                if (_stopAsked) throw new OperationCanceledException(_cancel.Token);
                stop.Token.ThrowIfCancellationRequested();
                _parts = parts;
                if (parts?.Vision is { } lane) lane.Guided = _guides;
                // Now with its levels and keys; or it has ended while this started, and then nothing holds the words back any more.
                if (_practice is { } practice) SetPractice(practice);
                else if (parts is not null) parts.Session.Practice = null;
                handsFree = _options.HandsFree;
                ApplySwitches();
                State = EngineState.Ready;
                LogLongerRequests(_longerRequests, "the start");
            }
            // Switched while it started.
            if (handsFree != with.HandsFree) parts?.Speech.SetHandsFree(handsFree);
            if (_longerRequests) parts?.LateModelServer?.Start();
        }
        catch (Exception e)
        {
            bool cancelled;
            lock (_gate)
            {
                cancelled = e is OperationCanceledException && (_stopAsked || stop.IsCancellationRequested);
                _stopAsked = true;
            }
            if (!cancelled) problem = Explain(_started.Starting, e);
            await _started.StopAsync().ConfigureAwait(false);
            lock (_gate)
            {
                Problem = problem;
                State = cancelled ? EngineState.Stopped : EngineState.Failed;
            }
            Changed?.Invoke();
            throw;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Stops everything in the reverse order of the start; done when it has stopped. While it starts, that start is cancelled
    /// first. Any number of times, from any thread.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Task starting, stopping;
        bool changed = false, cancel = false;
        lock (_gate)
        {
            _stopAsked = true;
            switch (State)
            {
                case EngineState.NotStarted:
                    State = EngineState.Stopped;
                    changed = true;
                    break;
                case EngineState.Starting:
                    cancel = true;
                    break;
                case EngineState.Ready:
                    State = EngineState.Stopping;
                    changed = true;
                    _stop = Task.Run(RunStopAsync);
                    break;
            }
            (starting, stopping) = (_start, _stop);
        }
        if (cancel) await _cancel.CancelAsync().ConfigureAwait(false);
        if (changed) Changed?.Invoke();
        try
        {
            await starting.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Whoever started it hears about it; here it only matters that it has ended.
        }
        await stopping.ConfigureAwait(false);
    }

    private async Task RunStopAsync()
    {
        await _started.StopAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _parts = null;
            _bar = null;
            Problem = null;
            Paused = false;
            State = EngineState.Stopped;
        }
        Changed?.Invoke();
    }

    /// <summary>Listen without the talk key, or only while it is held.</summary>
    public void SetHandsFree(bool on)
    {
        EngineParts? parts;
        lock (_gate)
        {
            _options = _options with { HandsFree = on };
            parts = _parts;
        }
        if (parts is null) OnHandsFree(on); // a running one hears it from the talk key's switch
        else parts.Speech.SetHandsFree(on);
    }

    /// <summary>Off: it understands and shows what it would do, and does nothing.</summary>
    public void SetActing(bool on) => SetOptions(o => o with { Act = on });

    /// <summary>
    /// Ask the language model about what the grammar does not know (Block 6b), or not. With <see cref="VoiceOptions.ModelServerWhenWanted"/>
    /// the first "on" also starts the model server; "off" leaves it running. Each start and each change is a line in the log
    /// (27 Dec 2026: they had been off for three days, and nothing said since when or why).
    /// </summary>
    /// <param name="by">What has changed it, for the log: "the page settings/03-features".</param>
    public void SetLongerRequests(bool on, string by = "")
    {
        LateModelServer? late;
        lock (_gate)
        {
            // Before the start it is only what the start begins with.
            if (on != _longerRequests && State != EngineState.NotStarted) LogLongerRequests(on, by.Length > 0 ? by : "not known");
            _longerRequests = on;
            ApplySwitches();
            late = _parts?.LateModelServer;
        }
        if (on) late?.Start();
    }

    /// <summary>
    /// True does the same as saying "go to sleep", false the same as "wake up": in order with what is said, and
    /// <see cref="Paused"/> follows. Nothing happens while the engine does not run.
    /// </summary>
    public void SetPaused(bool on) => _parts?.Session.PausePressed(on);

    /// <summary>Asks the language model two short questions, and says how many seconds that took; null: it doesn't run or gave no answer.</summary>
    public async Task<double?> TimeLongerRequestAsync()
    {
        if (_parts is not { Slm: { HasAnswered: true } slm }) return null;
        var since = System.Diagnostics.Stopwatch.StartNew();
        return (await slm.TestAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false)).Answered ? since.Elapsed.TotalSeconds : null;
    }

    /// <summary>True does the same as saying "dictation mode", false the same as "command mode".</summary>
    public void SetDictation(bool on) => _parts?.Session.ModePressed(on ? global::VoicePc.Routing.ControlAction.DictationMode : global::VoicePc.Routing.ControlAction.AutoMode);

    /// <summary>Sounds when it starts listening, asks, or can't do something. They come from the bar, so there are none while it is hidden.</summary>
    public bool Sounds
    {
        get
        {
            lock (_gate) return _sounds;
        }
    }

    /// <summary>Counts at once: a bar that is shown is replaced by one with the state of this moment.</summary>
    public void SetSounds(bool on)
    {
        IBarKeeper? bar;
        lock (_gate)
        {
            if (_sounds == on) return;
            _sounds = on;
            bar = _bar;
        }
        bar?.OnSounds();
    }

    /// <summary>
    /// Listens to the microphone for up to 5 seconds and says how loud it was; null while the engine does not run. Nothing that is
    /// said meanwhile is done, typed or recorded.
    /// </summary>
    public async Task<MicrophoneTest?> TestMicrophoneAsync(CancellationToken stop = default) =>
        _parts is { } parts && State == EngineState.Ready ? await parts.TestMicrophoneAsync(TimeSpan.FromSeconds(5), stop).ConfigureAwait(false) : null;

    /// <summary>
    /// After the PC was asleep: uses each part once and says which of them no longer answer ("the microphone"); empty when all do.
    /// It takes up to 20 seconds, and the engine can be used meanwhile; while the PC is locked it waits. A new engine is what helps.
    /// </summary>
    public async Task<IReadOnlyList<string>> CheckAsync(CancellationToken stop = default)
    {
        if (_parts is not { } parts) return [];
        try
        {
            while (!IsStopping && !TalkKeyCheck.CanTell(parts.Windows)) await Task.Delay(1000, stop).ConfigureAwait(false);
            if (IsStopping) return [];
            var silent = await parts.CheckAsync(_options, _longerRequests, stop).ConfigureAwait(false);
            if (!IsStopping) Print(silent.Count == 0 ? "  (checked: everything answers)" : $"  (checked: no answer from {string.Join(" and ", silent)})");
            return IsStopping ? [] : silent;
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            return []; // it stops
        }
    }

    /// <summary>
    /// Shows the status bar or takes it away; the engine runs on. Also before the start. A question, and a warning that something
    /// was not done, bring it back. Nothing happens without a bar (<see cref="VoiceOptions.Bar"/>).
    /// </summary>
    public void ShowBar(bool on)
    {
        IBarKeeper? bar;
        lock (_gate)
        {
            _barWanted = on;
            bar = _bar;
        }
        if (on) _ = bar?.ShowAsync();
        else bar?.Hide();
    }

    /// <summary>What the user has chosen about pointing and gestures, while it runs. Not for what needs other models: that is read at the start.</summary>
    public void SetGestures(GestureChoices choices)
    {
        if (_parts?.Vision is not { } vision) return; // the next start has them
        lock (_gate)
        {
            if (choices == _gestures) return;
            _gestures = choices;
        }
        vision.Use(choices.ForTheLane);
    }

    private GestureChoices? _gestures;

    /// <summary>The window with the camera's picture is open.</summary>
    public bool IsCameraShown => _parts?.Vision?.IsShown == true;

    /// <summary>The camera is on, or just opening; <see cref="Changed"/> says when that is another one. Null: there is none to turn on, because face and hands are not used.</summary>
    public bool? CameraOn => _parts?.Vision is { Flag.Camera: true } vision ? vision.Look.CameraOn : null;

    /// <summary>The same as "camera on" and "camera off".</summary>
    /// <param name="why">For the camera's log: "the icon's menu".</param>
    public void TurnCamera(bool on, string why)
    {
        if (_parts?.Vision is { Flag.Camera: true } vision) Task.Run(() => vision.Command(on ? Assistant.Vision.VisionCommand.CameraOn : Assistant.Vision.VisionCommand.CameraOff, why));
    }

    /// <summary>Opens or closes the window with the camera's picture; <see cref="Changed"/> says when that is done. Only with the camera's gestures.</summary>
    public void ShowCamera(bool on)
    {
        if (_parts?.Vision is { } vision) Task.Run(() => vision.Show(on));
    }

    /// <summary>The head moves the pointer from now on, also when "pointer off" was said before. Without the camera nothing happens.</summary>
    public void PointWithHead()
    {
        if (_parts?.Vision is { State.PointerOn: false } vision) Task.Run(() => vision.Command(Assistant.Vision.VisionCommand.PointerOn, "set-up"));
    }

    /// <summary>
    /// The program's own pages go through setting up the camera now: nothing is measured by itself, the pointer stays still, and gestures are only told to
    /// <see cref="PracticeListener.GestureMade"/>. It can be set before the start, and a new engine needs it again.
    /// </summary>
    public void Guide(bool on)
    {
        lock (_gate)
        {
            _guides = on;
            if (_parts?.Vision is { } vision) vision.Guided = on;
        }
    }

    internal bool Guides => _guides;

    private volatile bool _guides;

    /// <summary>Measures the head, or one gesture of the face, while <see cref="Guide"/> is on. <see cref="PracticeListener.Measured"/> says how it goes. False: there is no camera to do it with.</summary>
    public bool Measure(FaceStep what, string? gesture = null)
    {
        if (_parts?.Vision is not { Flag.Camera: true } vision) return false;
        vision.Measure(what switch { FaceStep.Head => Assistant.Vision.Measuring.Head, FaceStep.Gesture => Assistant.Vision.Measuring.Face, _ => Assistant.Vision.Measuring.Nothing }, gesture);
        return true;
    }

    /// <summary>
    /// Practice for whoever listens; null ends it. Meanwhile only what stays in the program's own window is done, whatever is said.
    /// It can be set before the start, and a new engine needs it again.
    /// </summary>
    public void SetPractice(PracticeListener? listener)
    {
        lock (_gate)
        {
            _stopPractice?.Invoke();
            _stopPractice = null;
            var changes = _practice is null != listener is null;
            _practice = listener;
            if (changes) _parts?.Vision?.AroundChanged(listener is null ? "practice off" : "practice on");
            if (listener is null || _parts is not { } parts) return;
            void Level(global::VoicePc.Speech.SpeechEvent e)
            {
                if (e is global::VoicePc.Speech.InputLevel level) listener.Level(level.RmsDbfs);
            }
            var lookedAt = 0L;
            void Look(Assistant.Vision.FrameResult result)
            {
                if (result.FrameTMs - lookedAt < 250) return;
                lookedAt = result.FrameTMs;
                listener.Camera(new CameraSees(result.FacePresent, result.Hand is not null, parts.Vision?.Engine?.Light ?? 1));
            }
            void Key() => listener.Key(parts.Speech.Activation.TalkKeyHeld, parts.Speech.Activation.HandsFree);
            parts.Session.Practice = listener.Heard;
            parts.Speech.OnEvent += Level;
            parts.Speech.Activation.Changed += Key;
            if (parts.Vision?.Engine is { } sees) sees.Observed += Look;
            void Measured(Assistant.Vision.MeasureNow now) => listener.Measured(FaceProgress.Of(now));
            if (parts.Vision is { } lane)
            {
                lane.Measured += Measured;
                lane.GestureMade += listener.GestureMade;
            }
            _stopPractice = () =>
            {
                parts.Session.Practice = null;
                parts.Speech.OnEvent -= Level;
                parts.Speech.Activation.Changed -= Key;
                if (parts.Vision?.Engine is { } saw) saw.Observed -= Look;
                if (parts.Vision is not { } before) return;
                before.Measured -= Measured;
                before.GestureMade -= listener.GestureMade;
            };
        }
    }

    /// <summary>Before the first word is heard, so that nothing that is said slips through while it starts.</summary>
    internal Action<PracticeHeard>? PracticeFromTheStart
    {
        get
        {
            lock (_gate) return _practice?.Heard;
        }
    }

    private PracticeListener? _practice;
    private Action? _stopPractice;

    /// <summary>
    /// Types these words where the keyboard is, to see that typing works; null: it does not act, or nothing of its own is in front, so
    /// nothing is typed. False: it did not work.
    /// </summary>
    public async Task<bool?> TryTypingAsync(string text) => _parts is { } parts && State == EngineState.Ready ? await parts.Session.TryTypingAsync(text).ConfigureAwait(false) : null;

    /// <summary>What can be said now, as the bar's own "What can I say" lists it. Empty while the engine does not run.</summary>
    public IReadOnlyList<SayableGroup> WhatCanISay() => _parts is { } parts
        ? [.. BarHelp.Sections(parts.Commands, parts.Session.ListeningMode ?? Mode.Command, _options.Features?.Dictation != false, _options.Dictation?.StartsInTextBoxes, camera: parts.Vision is not null && _options.Gesture.Camera, points: parts.Vision is not null && _options.Gesture.Head).Select(s => new SayableGroup(s.Title, [.. s.Items.Select(i => new Sayable(i.Phrase, i.Note ?? ""))]))]
        : [];

    // ---- For the voice console and the tests ---------------------------------------------------

    /// <summary>What runs, for the console's typed commands.</summary>
    internal EngineParts Parts => _parts ?? throw new InvalidOperationException("The engine does not run.");

    /// <summary>
    /// The options as they are now, to start another engine the same way: with what was switched since (acting, contract
    /// messages, and hands-free also by a double tap of the talk key).
    /// </summary>
    internal VoiceOptions Options
    {
        get
        {
            lock (_gate) return _parts is { } parts ? _options with { HandsFree = parts.Speech.Activation.HandsFree } : _options;
        }
    }

    internal bool LongerRequests => _longerRequests;

    /// <summary>Longer requests are on, and their model has answered since the start. Before that <see cref="CheckAsync"/> can't tell.</summary>
    public bool AsksTheModel => _longerRequests && _parts?.Slm.HasAnswered == true;

    internal EngineHost Host => _host;

    /// <summary>What was started, in order, and what was stopped.</summary>
    internal StopList Started => _started;

    internal void SetOptions(Func<VoiceOptions, VoiceOptions> change)
    {
        lock (_gate)
        {
            _options = change(_options);
            ApplySwitches();
        }
    }

    private void LogLongerRequests(bool on, string by)
    {
        // It opens the file only for this line, so it needs nothing that is stopped with the engine.
        using var log = new VoiceLog(_options.LogPath, logWords: false);
        log.Write(VoiceLog.LongerRequestsEntry(on, by));
    }

    private void ApplySwitches()
    {
        if (_parts is not { } parts) return;
        parts.Longer.Switch(_longerRequests);
        parts.Session.Options = parts.Session.Options with { Act = _options.Act, Json = _options.Json };
        parts.Pipeline.Escalation.Enabled = _longerRequests;
    }

    /// <summary>One line to the host, one at a time.</summary>
    internal void Print(string line)
    {
        lock (_printGate) _host.Print(line);
    }

    /// <summary>True from the moment a stop was asked for: what ends then was meant to.</summary>
    internal bool IsStopping
    {
        get
        {
            lock (_gate) return _stopAsked;
        }
    }

    /// <summary>The start has made what shows the bar; done when the bar is there, if it is wanted.</summary>
    internal async Task UseBarAsync(IBarKeeper bar)
    {
        lock (_gate)
        {
            _bar = bar;
            if (!_barWanted) return;
        }
        await bar.ShowAsync().ConfigureAwait(false);
        lock (_gate)
        {
            if (_barWanted) return;
        }
        bar.Hide(); // no longer wanted while it opened
    }

    void IBarOwner.OnBarChanged() => Changed?.Invoke();

    internal void OnCameraShown() => Changed?.Invoke();

    internal void OnCameraOn() => Changed?.Invoke();

    void IBarOwner.OnBarClosed()
    {
        lock (_gate)
        {
            if (_stopAsked) return;
            _barWanted = false;
        }
        BarClosed?.Invoke();
    }

    void IBarOwner.OnBarCameBack()
    {
        lock (_gate) _barWanted = true;
        Changed?.Invoke();
    }

    bool IBarOwner.IsStopping => IsStopping;

    void IBarOwner.Print(string line) => Print(line);

    /// <summary>The microphone's state: no sound is a problem to show, not a reason to stop, because it comes back by itself.</summary>
    internal void OnFence(string why)
    {
        Print($"  ! Stopped: {why}. Nothing more is clicked or typed.");
        Host.FenceBroke?.Invoke(why);
    }

    internal void OnMicrophone(EngineProblem? problem)
    {
        lock (_gate)
        {
            if (State is not (EngineState.Starting or EngineState.Ready) || Problem == problem) return;
            Problem = problem;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// An error on one of the engine's threads that nothing in it has caught. The program around it finds out about it, and
    /// says it here. What still works after it is not known, so the engine should be stopped.
    /// </summary>
    public void OnError(Exception e)
    {
        Print($"  ! nothing has caught this: {e}");
        OnMicrophone(new EngineProblem(EngineProblemKind.Stopped, $"There was an error. {e.Message}"));
    }

    /// <summary>Hands-free was turned on or off, by whoever did it.</summary>
    internal void OnHandsFree(bool on)
    {
        lock (_gate)
        {
            if (HandsFree == on) return;
            HandsFree = on;
        }
        _parts?.Vision?.AroundChanged(on ? "hands-free on" : "hands-free off");
        Changed?.Invoke();
    }

    /// <summary>The listening mode, whoever changed it: a voice command, the bar or the program around the engine.</summary>
    internal void OnMode(Mode mode)
    {
        lock (_gate)
        {
            if (Paused == (mode == Mode.Sleep)) return;
            Paused = mode == Mode.Sleep;
        }
        _parts?.Vision?.AroundChanged(mode == Mode.Sleep ? "paused" : "listening again");
        Changed?.Invoke();
    }

    private static EngineProblem Explain(EngineProblemKind starting, Exception e) => (starting, e) switch
    {
        (EngineProblemKind.MissingModels, FileNotFoundException or DirectoryNotFoundException) => new(starting, $"The speech models are not on this PC. {e.Message}"),
        (EngineProblemKind.MissingModels, InvalidDataException) => new(starting, $"The speech models are damaged. {e.Message}"),
        (EngineProblemKind.BrokenSettings, _) => new(starting, $"A settings file in the data folder can't be read. {e.Message}"),
        _ => new(EngineProblemKind.Other, $"Voice control did not start. {e.Message}"),
    };
}

/// <summary>
/// What an engine has started, so that it can be stopped in the reverse order, as nested "using" blocks would: whatever was
/// started last, and may use what was there before it, goes first.
/// </summary>
internal sealed class StopList(Action<string> print)
{
    private readonly Stack<(string Name, Func<ValueTask> Stop)> _running = new();

    /// <summary>What is being started now, to explain a start that fails.</summary>
    public EngineProblemKind Starting { get; set; } = EngineProblemKind.Other;

    /// <summary>Every name in the order it was started.</summary>
    public List<string> Started { get; } = [];

    /// <summary>Every name in the order it was stopped.</summary>
    public List<string> Stopped { get; } = [];

    /// <summary>Remembers something that runs from now on. Null: it is not used this time.</summary>
    public T Add<T>(string name, T started)
    {
        switch (started)
        {
            case IAsyncDisposable a: Add(name, a.DisposeAsync); break;
            case IDisposable d: Add(name, () => { d.Dispose(); return ValueTask.CompletedTask; }); break;
            case null: break;
            default: throw new ArgumentException($"{name} can't be stopped.", nameof(started));
        }
        return started;
    }

    public void Add(string name, Func<ValueTask> stop)
    {
        Started.Add(name);
        _running.Push((name, stop));
    }

    /// <summary>Stops all of it. Something that fails to stop is printed, and the rest still stops.</summary>
    public async Task StopAsync()
    {
        while (_running.TryPop(out var next))
        {
            Stopped.Add(next.Name);
            try
            {
                await next.Stop().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                print($"  ! {next.Name} did not stop: {e.GetType().Name}: {e.Message}");
            }
        }
    }
}
