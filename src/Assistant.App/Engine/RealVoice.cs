using System.Diagnostics;
using System.Windows.Threading;
using Assistant.Bar;
using Assistant.Speech.VoicePc;
using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>
/// The real engine behind the windows, and the only place in the app that uses it. Whatever is asked of the engine is done
/// on other threads, one thing after another, so a window never waits for it.
/// </summary>
internal sealed class RealVoice : IVoice
{
    /// <summary>What the engine prints holds spoken words: this many lines stay in memory, and none goes to a file.</summary>
    public const int LinesKept = 500;

    /// <summary>Why it can't start next to the voice console.</summary>
    private const string ConsoleRuns = "The voice console is running. It uses the talk key too, so only one of the two can run. Close the console, and then try again.";

    private readonly Func<VoiceSettings, Action<string>, VoiceEngine> _make;
    private readonly EngineTurn? _turn;
    private readonly UserFiles _files;
    private readonly RealYourWords _yourWords;
    private readonly IMicrophones? _microphones;
    private readonly ICameras? _cameras;
    private readonly Lock _gate = new();
    private readonly Queue<string> _lines = new();
    private VoiceEngine _engine;
    /// <summary>What <see cref="_engine"/> was made with.</summary>
    private VoiceSettings _running;
    /// <summary>The short names for apps that <see cref="_engine"/> was made with: it reads them only at its start.</summary>
    private int _appNames;
    private VoiceSettings _wanted;
    private WentBack? _wentBack;
    private bool _restarting;
    private int _checking;
    private int _changes;
    private Task _work = Task.CompletedTask;
    private bool _stopping;
    private string? NothingToPlay { get; init; }

    /// <summary>The recordings that it hears instead of the microphone; null: the microphone.</summary>
    public PlayedFiles? Played { get; private init; }

    /// <summary>A test that acts in one program only has ended, and this is why; null: it has not.</summary>
    public string? WhyStopped { get; private set; }

    /// <param name="make">Makes an engine with these settings, which prints to what it is given. An engine starts once, so each start needs a new one.</param>
    /// <param name="turn">Keeps it apart from the voice console, and from a copy of the app that is still stopping. Null in tests.</param>
    /// <param name="files">What the user has added and taught, for each engine and for our pages. Null in tests: only in memory.</param>
    /// <param name="microphones">Windows' microphones, for the list on the page. Null in tests: none are known.</param>
    /// <param name="cameras">The same with the cameras.</param>
    public RealVoice(Func<VoiceSettings, Action<string>, VoiceEngine> make, VoiceSettings settings, EngineTurn? turn = null, UserFiles? files = null, IMicrophones? microphones = null, ICameras? cameras = null)
    {
        _files = files ?? new UserFiles(null);
        _yourWords = new RealYourWords(_files, Keep);
        _files.Changed += OnFiles;
        Activity = new RealActivity(_files);
        _cameras = cameras;
        if (cameras is not null) cameras.Changed += () => CamerasChanged?.Invoke();
        _microphones = microphones;
        if (microphones is not null)
        {
            microphones.Changed += OnMicrophones;
            microphones.Ready.ContinueWith(_ => OnMicrophones(), TaskScheduler.Default);
        }
        (_make, _turn, _running, _wanted) = (make, turn, settings, settings);
        _appNames = -1; // none has started yet
        // From now on, so that a console that starts now finds it.
        _turn?.Take();
        _engine = make(settings, Keep);
        Now = Look(_engine);
    }

    /// <summary>Call it on the thread of the windows, and AppFolders.Use before it.</summary>
    /// <param name="act">False: it understands and shows what it would do, and does nothing.</param>
    /// <param name="startModelServer">False: longer requests only work when their model already runs.</param>
    /// <param name="play">A recording, or a folder with some, that it hears instead of the microphone. For tests.</param>
    /// <param name="folder">Where the user's own files are.</param>
    /// <param name="updates">New versions; null: this copy is not installed.</param>
    /// <param name="bar">The app's own status bar; null: the engine opens the partner's.</param>
    /// <param name="playNew"><paramref name="play"/> is a folder, and it hears what comes into it. For tests.</param>
    /// <param name="onlyIn">It acts only in the windows of this process, and the app ends when it would act anywhere else. For tests.</param>
    public static RealVoice Create(VoiceSettings settings, bool act, bool startModelServer, string folder, string? settingsFile = null, string? play = null, bool playRound = false, bool beside = false, IUpdates? updates = null, OwnBar? bar = null, bool playNew = false, string? onlyIn = null)
    {
        var played = play is null ? null : playNew ? PlayedFiles.Following(play) : PlayedFiles.Open(play, playRound);
        RealVoice voice = null!;
        // Made on the thread of our windows.
        var ours = Dispatcher.CurrentDispatcher;
        var window = new HostWindow(AppInfo.SpokenName, () => voice.OpenAsked?.Invoke(), handle => OwnWindowReader.Read(ours, handle)) { Quit = () => voice.QuitAsked?.Invoke() };
        var files = new UserFiles(folder);
        var places = AppFolders.Now;
        var store = new ModelStore(places.Models, folder, [.. ((string?[])[AppFolders.DeveloperModels, AppFolders.ModelsOfTheProgram]).OfType<string>()], partOfProgram: AppFolders.ModelsOfTheProgram);
        // One for all engines, so that the panel keeps its words when voice control starts again. Without our bar there is no panel.
        var dictated = bar is null ? null : new DictatedText(files);
        voice = new RealVoice((s, print) => Make(s, print, act, startModelServer, window, bar, () => voice._overlay, files, played, ModelPlaces.Of(store.Disk, places.Cache, places.CacheIsShared), dictated, onlyIn, why =>
        {
            voice.WhyStopped = why;
            voice.QuitAsked?.Invoke();
        }), settings, beside ? null : new EngineTurn(EngineProgram.App), files, new WindowsMicrophones(), new WindowsCameras())
        {
            Bar = bar,
            Panel = dictated is null || bar is null ? null : new OwnPanel(dictated, bar),
            SettingsFile = settingsFile,
            Updates = updates ?? new NoUpdates(),
            Removal = beside ? new NoRemoval() : RealRemoval.OfThisCopy(),
            SetUp = SetUpParts.In(folder, () => store.Disk),
            Parts = new RealParts(store),
            Models = new RealModels(store, () => voice.LetGoAsync()),
            Store = store,
            Disk = () => store.Disk,
            Errors = new ErrorList(folder),
            Acts = act,
            Played = played,
            NothingToPlay = play is not null && played is null ? $"There is no .wav file at {Path.GetFullPath(play)}." : null,
        };
        store.FilesChanged += voice.OnModels;
        return voice;
    }

    private static VoiceEngine Make(VoiceSettings s, Action<string> print, bool act, bool startModelServer, HostWindow window, OwnBar? bar, Func<HostOverlay?>? overlay, UserFiles files, PlayedFiles? played, ModelPlaces? models = null, DictatedText? dictated = null, string? onlyIn = null, Action<string>? fenceBroke = null)
    {
        // The console's own options, so that "Face and hands" is exactly what --gesture is.
        List<string> options = [];
        if (!act) options.Add("--no-act");
#if DEBUG
        // A test with recordings: what they say and what the model answers goes into a log of the test, and nothing into the user's own.
        if (played is not null && Environment.GetEnvironmentVariable("ASSISTANT_TEST_LOG") is { Length: > 0 } testLog) options.AddRange(["--log", testLog, "--log-words"]);
#endif
        if (!startModelServer) options.Add("--no-slm-start");
        if (s.HandsFree) options.Add("--hands-free");
        if (!s.IgnoreOthers) options.Add("--no-voice-gate");
        // Without its models it can't start; it does when they have arrived.
        if (s.UsesCamera && models is not { Camera: null }) options.Add("--gesture");
        else if (s.ClickThis) options.Add("--gesture=mouse");
        var engine = new VoiceEngine(VoiceOptions.Parse(options) with { ModelServerWhenWanted = true, Models = models, Gestures = Gestures(s) with { IsMissing = s.UsesCamera && models is { Camera: null } }, Features = new FeatureChoices(s.Dictation, s.ListsByVoice), MicrophoneId = s.Microphone?.Id, Played = played, OnlyIn = onlyIn, TalkKey = s.TalkKey,
            Dictation = new DictationChoices(s.TidyDocuments, s.TidyEditors, s.IndianNumbers, s.LearnCorrections) { StartsInTextBoxes = s.StartsInTextBoxes } }, new EngineHost { Print = print, Window = window, Files = files, Bar = bar, Overlay = overlay, Dictated = dictated, FenceBroke = fenceBroke });
        engine.SetLongerRequests(s.LongerRequests);
        engine.SetSounds(s.Sounds);
        engine.ShowBar(s.IsBarShown);
        return engine;
    }

    private static GestureChoices Gestures(VoiceSettings s) => new(Pointing: s.ClickThis)
    {
        Head = s.PointWithHead, Face = s.FaceGestures, Hands = s.HandGestures, On = s.Gestures, ClickByHolding = s.ClickByHolding, Steadiness = s.Steadiness,
        Camera = s.Camera, CameraOffWhenAway = s.CameraOffWhenAway,
    };

    /// <summary>The app's own status bar; null in tests.</summary>
    public OwnBar? Bar
    {
        get;
        init
        {
            field = value;
            if (value is null) return;
            value.HiddenByUser += () => ShowBar(false);
            value.Pressed += OnBarPressed;
            value.Trouble += (what, error) => Note($"  ! {what}{(error is null ? "" : $": {error.GetType().Name}: {error.Message}")}", error);
            value.Failed += () => Update(_engine);
        }
    }

    internal void OnBarPressed(BarAct act)
    {
        switch (act)
        {
            case BarAct.TryAgain:
                TryAgain();
                break;
            case BarAct.WaitForMicrophone when Wanted.Microphone is { } missing:
                Bar?.Change(w => w with { WaitsFor = missing.Name });
                _waitsForMicrophone = true;
                Pause(true);
                break;
            case BarAct.UseThisMicrophone:
                break; // it does already
            case BarAct.UndoFix:
                Panel?.Undo();
                break;
            default:
                BarPressed?.Invoke(act);
                break;
        }
    }

    // ---- The chosen microphone -------------------------------------------------------------------------------------

    private bool _microphoneGone;
    private volatile bool _looksForMicrophone;
    private volatile bool _waitsForMicrophone;
    /// <summary>The engine that was paused; null: none, or it was woken up.</summary>
    private VoiceEngine? _pausedIn;

    /// <summary>
    /// Says it once when the chosen microphone is not there. The engine goes on with the PC's own by itself, and takes the chosen one again when it is back;
    /// only when the user would rather wait, it is paused until then.
    /// </summary>
    private void LookForMicrophone()
    {
        if (Bar is not { } bar || !_looksForMicrophone || Microphones is not { } there) return;
        var chosen = Wanted.Microphone;
        // With no microphone at all there is none to go on with: the bar says that by itself.
        if (chosen is not null && there.Count == 0) return;
        var gone = chosen is not null && !there.Any(m => m.Id.Equals(chosen.Id, StringComparison.OrdinalIgnoreCase));
        lock (_gate)
        {
            if (gone == _microphoneGone) return;
            _microphoneGone = gone;
        }
        bar.Tell(gone ? AppNoteKind.MicrophoneGone : AppNoteKind.MicrophoneBack, chosen?.Name ?? "", "", 0);
        if (gone || !_waitsForMicrophone) return;
        Pause(false);
    }

    public void SetAppearance(Theme.Appearance appearance) => Bar?.Change(w => w with { Appearance = appearance });

    /// <summary>What is drawn over other apps; null: as in the voice console. The engine asks for it each time.</summary>
    private volatile HostOverlay? _overlay;
    private static readonly Lazy<byte[]?> NumberFont = new(() =>
    {
        using var file = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assistant.Theme;component/Fonts/RobotoMono-Bold.ttf", UriKind.Absolute))?.Stream;
        if (file is null) return null;
        var bytes = new MemoryStream();
        file.CopyTo(bytes);
        return bytes.ToArray();
    });

    public void SetOverlay(System.Windows.Media.Color line, System.Windows.Media.Color halo, System.Windows.Media.Color onLine)
    {
        _overlay = new HostOverlay(Of(line), Of(halo), Of(onLine), NumberFont.Value);

        static uint Of(System.Windows.Media.Color c) => (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);
    }

    public void KeepFree(System.Windows.Rect? card) => Bar?.Change(w => w with { KeepFree = card });

    /// <summary>What was dictated, and the panel that shows it; null in tests.</summary>
    public OwnPanel? Panel
    {
        get;
        init
        {
            field = value;
            if (value is null) return;
            value.ClosedByUser += () => PanelClosed?.Invoke();
            value.Learns(Wanted.LearnCorrections);
        }
    }

    public event Action? PanelClosed;

    public void UseWords(bool panel, bool marks, bool showsEmpty) => Panel?.Use(panel, marks, showsEmpty);

    public void PlaceBar(bool atBottom) => Bar?.Change(w => w with { AtBottom = atBottom });

    public IParts Parts { get; init; } = new RealParts();

    /// <summary>--models-from: a server of one's own, to try the downloads with.</summary>
    public static void DownloadFrom(string address) => DownloadPlace.Ours = new Uri(address.TrimEnd('/') + "/");

    public IStartUp? StartUp { get; init; } = new RealStartUp();

    public IModels Models { get; init; } = new Pretend.PretendModels();

    /// <summary>What <see cref="Models"/> is made of; the downloads end with the app.</summary>
    private ModelStore? Store { get; init; }

    private bool _wasStarted;

    /// <summary>A model was got, removed or moved. The engine reads them when it starts.</summary>
    internal void OnModels() => Do(async () =>
    {
        if (!_wasStarted) return; // the first start has them
        var paused = Now.IsPaused; // it stays quiet when the user had asked for that
        if (_engine.State == EngineState.Ready)
        {
            await RestartAsync(anyway: true).ConfigureAwait(false);
            return;
        }
        // It was stopped for this, or did not start for want of a model.
        await _engine.DisposeAsync().ConfigureAwait(false);
        if (!Renew(Wanted)) return;
        await StartAsync().ConfigureAwait(false);
        if (paused) _engine.SetPaused(true);
    });

    /// <summary>Stops the engine, so that the files of its models can go. <see cref="OnModels"/> starts it again.</summary>
    private Task LetGoAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Do(async () =>
        {
            try
            {
                await _engine.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                done.SetResult();
            }
        });
        // When the app ends meanwhile, it stops the engine itself.
        return Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(20)));
    }

    public IPermissions Permissions { get; } = new RealPermissions();

    /// <summary>The file with the settings, which the engine knows nothing about.</summary>
    public string? SettingsFile { get; init; }

    public Task<string?> SaveCopyAsync(string to) => Task.Run(() => _files.SaveCopyAsync(to, SettingsFile));

    public Task<string?> ForgetEverythingAsync() => Task.Run(async () =>
    {
        var problem = await _files.ForgetEverythingAsync().ConfigureAwait(false);
        // What the engine prints has spoken words in it.
        lock (_lines) _lines.Clear();
        Bar?.Forget();
        Panel?.Forget();
        // Its memory of the last sentences, and of head and face, goes with it.
        if (Now.IsRunning) Do(() => RestartAsync(anyway: true));
        return problem;
    });

    /// <summary>Why it is of no use to open the app now; null when it can start.</summary>
    public string? WhyNot => _turn is { OtherRuns: true } ? ConsoleRuns : NothingToPlay;

    /// <summary>Two changes within this time are one new start.</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long after waking up the engine is checked.</summary>
    internal TimeSpan AfterSleep { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Which parts no longer answer. The tests say it themselves.</summary>
    internal Func<VoiceEngine, Task<IReadOnlyList<string>>> Check { get; init; } = engine => engine.CheckAsync();

    /// <summary>Whether something is going on that a new start would cut off. The tests say it themselves.</summary>
    internal Func<VoiceEngine, bool> IsBusy { get; init; } = engine => engine.IsBusy;

    bool IVoice.IsBusy => _engine.State == EngineState.Ready && IsBusy(_engine);

    public IUpdates Updates { get; init; } = new NoUpdates();

    public IRemoval Removal { get; init; } = new NoRemoval();

    public void Tell(AppNoteKind what, string name = "", string text = "", int percent = 0) => Bar?.Tell(what, name, text, percent);

    public event Action<BarAct>? BarPressed;

    public VoiceNow Now { get; private set; }

    public event Action? Changed;

    public event Action? OpenAsked;

    public event Action? QuitAsked;

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines) return [.. _lines];
        }
    }

    public void Start()
    {
        if (Bar is { } bar)
        {
            // At once, and not when the engine is ready: it says that voice control starts.
            bar.Open();
            bar.Show(Wanted.IsBarShown);
        }
        _looksForMicrophone = true;
        LookForMicrophone();
        Do(StartAsync);
        // What was being downloaded when the program ended goes on. It reads folders, so not here.
        if (Store is { } store) Task.Run(store.GoOn);
    }

    public void TryAgain() => Do(async () =>
    {
        if (Now.State is not (VoiceState.Failed or VoiceState.Broken)) return; // pressed twice
        var paused = Now.IsPaused; // it stays quiet when the user had asked for that
        await _engine.DisposeAsync().ConfigureAwait(false);
        if (!Renew(Wanted)) return;
        await StartAsync().ConfigureAwait(false);
        if (paused) _engine.SetPaused(true);
    });

    public void WokeUp()
    {
        // Windows can say it more than once.
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                // Windows, the microphone and the graphics chip need a moment themselves.
                await Task.Delay(AfterSleep).ConfigureAwait(false);
                if (Now.State == VoiceState.Broken) TryAgain();
                var engine = _engine;
                if (IsStopping || engine.State != EngineState.Ready) return;
                var silent = await CheckAsync(engine).ConfigureAwait(false);
                if (silent.Count > 0 && engine == _engine) Do(() => RestartAsync(anyway: true));
            }
            catch (Exception e)
            {
                Note($"  ! the check after sleep: {e.GetType().Name}: {e.Message}", e);
            }
            finally
            {
                Volatile.Write(ref _checking, 0);
            }
        });
    }

    // The bar says that it is being done.
    private async Task<IReadOnlyList<string>> CheckAsync(VoiceEngine engine)
    {
        Bar?.Change(w => w with { Phase = BarPhase.Checking });
        try
        {
            return await Check(engine).ConfigureAwait(false);
        }
        finally
        {
            Bar?.Say(Now);
        }
    }

    public Task<CheckResult?> CheckAsync() => Task.Run<CheckResult?>(async () =>
    {
        var engine = _engine;
        if (IsStopping || engine.State != EngineState.Ready) return null;
        var silent = await CheckAsync(engine).ConfigureAwait(false);
        var camera = (await Permissions.LookAsync().ConfigureAwait(false)).Camera;
        if (IsStopping || engine != _engine) return null; // another one runs by now
        if (silent.Count > 0) Do(() => RestartAsync(anyway: true));
        // The engine's own names for its parts.
        return new CheckResult(!silent.Contains("the microphone"), !silent.Contains("the talk key"), engine.AsksTheModel ? !silent.Contains("the language model") : null, camera, !silent.Contains("the camera"), !engine.AsksTheModel && Wanted.LongerRequests);
    });

    public SetUpParts? SetUp { get; init; }

    private PracticeListener? _practice;

    public IDisposable Practise(IPractises who)
    {
        var listener = new PracticeListener(who.OnLevel, heard => who.OnHeard(new Heard(heard.Text, heard.Kind switch
        {
            PracticeKind.Opens => HeardKind.Opens,
            PracticeKind.Clicks => HeardKind.Clicks,
            PracticeKind.ShowsNumbers => HeardKind.ShowsNumbers,
            PracticeKind.Types => HeardKind.Types,
            PracticeKind.Yes => HeardKind.Yes,
            PracticeKind.No => HeardKind.No,
            PracticeKind.Other => HeardKind.Other,
            _ => HeardKind.Nothing,
        }, heard.What, heard.Did)), who.OnKey, sees => who.OnCamera(sees.Face, sees.Hand, sees.Light))
        {
            Measured = m => who.OnMeasured(new FaceMeasured(m.Step == FaceStep.Head ? FaceMeasure.Head : FaceMeasure.Gesture, m.Point, m.Progress, m.Rests, m.Times, m.Level, m.IsDone, m.Trouble switch
            {
                FaceTrouble.None => FaceProblem.None,
                FaceTrouble.NoFace => FaceProblem.NoFace,
                FaceTrouble.TooSmall => FaceProblem.TooSmall,
                _ => FaceProblem.NotThere,
            })),
            GestureMade = who.OnGesture,
        };
        Use(listener);
        return new Practice(() => Use(null));

        void Use(PracticeListener? now)
        {
            lock (_gate)
            {
                // One window has closed after another one has opened: then the newer one goes on.
                if (now is null && _practice != listener) return;
                _practice = now;
            }
            // Away from the windows' thread, because it waits for the engine's lock.
            Task.Run(() =>
            {
                // One at a time, each with what is wanted by then, so that the last word is the last one.
                lock (_practiceGate)
                {
                    PracticeListener? wanted;
                    VoiceEngine engine;
                    lock (_gate) (wanted, engine) = (_practice, _engine);
                    engine.SetPractice(wanted);
                }
            });
        }
    }

    private readonly Lock _practiceGate = new();

    public bool Acts { get; init; } = true;

    private sealed class Practice(Action end) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0) end();
        }
    }

    public Task<bool?> TryTypingAsync(string text) => Task.Run(() => _engine.TryTypingAsync(text));

    public Task<double?> TimeLongerRequestAsync() => Task.Run(() => _engine.TimeLongerRequestAsync());

    public void Note(string line, Exception? error = null)
    {
        Keep(line);
        if (error is not null) Errors.Add("in the app", error);
    }

    private ErrorList Errors { get; init; } = new(null);

    private Func<PartsOnDisk> Disk { get; init; } = () => new PartsOnDisk();

    public Task<string?> SaveReportAsync(string to) => Task.Run(async () => await ReportFile.SaveAsync(to, $"{AppInfo.Name} {AppInfo.Version}", await PcCheck.OfThisPcAsync(Disk()).ConfigureAwait(false), SettingsFile, Errors).ConfigureAwait(false));

    /// <summary>
    /// An error on a thread that nothing has caught; the windows' own thread is not one of them. Without this it would end the
    /// app. Now it is said on Home and in the icon, and the engine is stopped.
    /// </summary>
    public void OnError(Exception e)
    {
        Errors.Add("in voice control", e);
        _engine.OnError(e);
    }

    public void Pause(bool on) => Do(() =>
    {
        // Said, it sleeps; pressed, it is paused. The bar says which.
        Bar?.Change(w => w with { PausedByHand = on });
        _engine.SetPaused(on);
        return Task.CompletedTask;
    });

    public void Dictate(bool on) => Do(() =>
    {
        _engine.SetDictation(on);
        return Task.CompletedTask;
    });

    public void ShowBar(bool on)
    {
        // Ours can do it now, whatever the engine is busy with.
        Bar?.Show(on);
        Use(Wanted with { IsBarShown = on });
    }

    public void Use(VoiceSettings settings, string by = "")
    {
        lock (_gate) _wanted = settings;
        LookForMicrophone();
        Panel?.Learns(settings.LearnCorrections);
        Do(() =>
        {
            ApplyAtOnce(settings, by);
            return Task.CompletedTask;
        });
        RestartSoon();
    }

    // The user has given an app another short name, or taken one away.
    private void OnFiles()
    {
        if (_appNames >= 0 && _files.Apps.Version != _appNames) RestartSoon();
    }

    /// <summary>A new start when one is needed, once for all changes that come within <see cref="Quiet"/>.</summary>
    private void RestartSoon()
    {
        int change;
        lock (_gate) change = ++_changes;
        if (!NeedsRestart) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(Quiet).ConfigureAwait(false);
            if (change == Volatile.Read(ref _changes)) Do(() => RestartAsync());
        });
    }

    private bool NeedsRestart
    {
        get
        {
            lock (_gate) return _wanted.NeedsRestartFrom(_running) || (_appNames >= 0 && _files.Apps.Version != _appNames);
        }
    }

    public IReadOnlyList<SayGroup> WhatCanISay() => [.. _engine.WhatCanISay().Select(g => new SayGroup(g.Title, [.. g.Items.Select(i => new SayItem(i.Words, i.Note))]))];

    public IReadOnlyList<MicrophoneChoice>? Microphones => _microphones is { Ready.IsCompleted: true } ? [.. _microphones.Now.Select(m => new MicrophoneChoice(m.Id, m.Name))] : null;

    public event Action? MicrophonesChanged;

    // Away from the windows' thread, because it waits for the engine's lock.
    public Task<MicrophoneHears?> TestMicrophoneAsync() => Task.Run<MicrophoneHears?>(async () => await _engine.TestMicrophoneAsync().ConfigureAwait(false) switch
    {
        MicrophoneTest.HearsYou => MicrophoneHears.You,
        MicrophoneTest.VeryQuiet => MicrophoneHears.Little,
        MicrophoneTest.NoSound => MicrophoneHears.Nothing,
        _ => null,
    });

    private void OnMicrophones()
    {
        MicrophonesChanged?.Invoke();
        LookForMicrophone();
    }

    public IReadOnlyList<string>? Cameras => _cameras?.Now;

    public event Action? CamerasChanged;

    public void TurnCamera(bool on) => Do(() =>
    {
        _engine.TurnCamera(on, "the icon's menu");
        return Task.CompletedTask;
    });

    public void ShowCamera(bool on) => Do(() =>
    {
        _engine.ShowCamera(on);
        return Task.CompletedTask;
    });

    private bool _guides;

    public void GuideFace(bool on, bool points = false)
    {
        // At once, so that an engine that starts at this very moment knows it.
        lock (_gate) _guides = on;
        Do(() =>
        {
            _engine.Guide(on);
            if (!on && points) _engine.PointWithHead();
            return Task.CompletedTask;
        });
    }

    public void MeasureFace(FaceMeasure what, string? gesture = null) => Do(() =>
    {
        _engine.Measure(what switch { FaceMeasure.Head => FaceStep.Head, FaceMeasure.Gesture => FaceStep.Gesture, _ => FaceStep.Nothing }, gesture);
        return Task.CompletedTask;
    });

    public IYourWords YourWords => _yourWords;

    public IActivity Activity { get; }

    public bool IsPretend => false;

    public Task StopAsync()
    {
        lock (_gate)
        {
            _stopping = true;
            var work = _work;
            return Task.Run(async () =>
            {
                // It goes from the screen now, and not when its turn comes in the order of the stop.
                _engine.ShowBar(false);
                Bar?.Show(false);
                if (Store is { } store) await store.DisposeAsync().ConfigureAwait(false);
                // Before the work that waits its turn: a start that runs ends early this way.
                await _engine.DisposeAsync().ConfigureAwait(false);
                await work.ConfigureAwait(false);
                await _engine.DisposeAsync().ConfigureAwait(false);
                if (Bar is { } bar) await bar.DisposeAsync().ConfigureAwait(false);
                _turn?.Dispose();
                _microphones?.Dispose();
                _cameras?.Dispose();
                await _yourWords.SavedAsync().ConfigureAwait(false);
                await Errors.Saved.ConfigureAwait(false);
            });
        }
    }

    private VoiceSettings Wanted
    {
        get
        {
            lock (_gate) return _wanted;
        }
    }

    private bool IsStopping
    {
        get
        {
            lock (_gate) return _stopping;
        }
    }

    /// <summary>The settings that need no new start.</summary>
    private void ApplyAtOnce(VoiceSettings settings, string by)
    {
        _engine.SetSounds(settings.Sounds);
        Bar?.Change(w => w with { Sounds = settings.Sounds });
        _engine.SetGestures(Gestures(settings));
        // The engine changes these two itself as well, so it is asked how they are.
        if (settings.HandsFree != _engine.HandsFree) _engine.SetHandsFree(settings.HandsFree);
        // Also when it is so already: the engine may only just be starting, and then it is asked later.
        _engine.ShowBar(settings.IsBarShown);
        if (Bar is not null) Update(_engine);
        if (settings.LongerRequests != _running.LongerRequests) _engine.SetLongerRequests(settings.LongerRequests, by);
        lock (_gate) _running = _running with { LongerRequests = settings.LongerRequests };
    }

    /// <summary>
    /// Stops the engine and starts one with the settings that are wanted now. When that one does not start, the settings before
    /// it come back, with the reason.
    /// </summary>
    /// <param name="anyway">Also with the same settings: a part of the engine no longer answers.</param>
    private async Task RestartAsync(bool anyway = false)
    {
        var before = _running;
        WentBack? back = null;
        // Changed back meanwhile, or it does not run: then "Try again" takes the new settings.
        if (!(anyway || NeedsRestart) || _engine.State != EngineState.Ready) return;
        lock (_gate) _restarting = true;
        Update(_engine);
        try
        {
            // What no longer answers may also never end what it does.
            await IdleAsync(anyway ? TimeSpan.FromSeconds(10) : Timeout.InfiniteTimeSpan).ConfigureAwait(false);
            if (!(anyway || NeedsRestart) || IsStopping) return;
            var paused = _engine.Paused;
            await _engine.DisposeAsync().ConfigureAwait(false);
            if (!Renew(Wanted)) return;
            await StartAsync().ConfigureAwait(false);
            if (_engine is { State: EngineState.Failed, Problem: var problem } && _running.NeedsRestartFrom(before))
            {
                lock (_gate) _wanted = _wanted.StartedAs(before);
                if (!Renew(Wanted)) return;
                await StartAsync().ConfigureAwait(false);
                back = new WentBack(_running, problem?.Text ?? "");
            }
            // The user had asked for quiet, and has not asked for anything else.
            if (paused) _engine.SetPaused(true);
        }
        finally
        {
            // Both at once: "it went back" is the last word about this start.
            lock (_gate) (_restarting, _wentBack) = (false, back ?? _wentBack);
            Update(_engine);
        }
    }

    /// <summary>Nobody speaks, and nothing is being done or asked, for a third of a second; or it has taken too long.</summary>
    private async Task IdleAsync(TimeSpan longest)
    {
        var since = Stopwatch.StartNew();
        for (var quiet = 0; quiet < 3 && !IsStopping && (longest == Timeout.InfiniteTimeSpan || since.Elapsed < longest) && _engine.State == EngineState.Ready; quiet = IsBusy(_engine) ? 0 : quiet + 1)
            await Task.Delay(100).ConfigureAwait(false);
    }

    /// <summary>Another engine in place of one that has stopped. False: the app ends, so none is needed.</summary>
    private bool Renew(VoiceSettings settings)
    {
        lock (_gate)
        {
            if (_stopping) return false;
            _engine = _make(settings, Keep);
            if (_practice is { } practice) _engine.SetPractice(practice);
            if (_guides) _engine.Guide(true);
            _running = settings;
            return true;
        }
    }

    private async Task StartAsync()
    {
        _wasStarted = true;
        var engine = _engine;
        engine.Changed += () => Update(engine);
        Update(engine);
        if (!await IsMyTurnAsync(engine).ConfigureAwait(false)) return;
        // Before it reads them: a change from here on needs another start.
        lock (_gate) _appNames = _files.Apps.Version;
        try
        {
            await engine.StartAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The engine has said why (Problem), and has stopped whatever it had started.
        }
    }

    private async Task<bool> IsMyTurnAsync(VoiceEngine engine)
    {
        while (_turn is not null && !_turn.Take())
        {
            if (_turn.OtherRuns)
            {
                lock (_gate) Now = Look(engine) with { State = VoiceState.Failed, Words = ConsoleRuns };
                Bar?.Say(Now);
                Changed?.Invoke();
                return false;
            }
            // The copy before this one has let go of the screen but not yet of the microphone: at most a few seconds.
            await Task.Delay(100).ConfigureAwait(false);
            if (IsStopping) return false;
        }
        return true;
    }

    /// <summary>Does something with the engine after everything asked before it, never on the caller's thread.</summary>
    private void Do(Func<Task> work)
    {
        lock (_gate)
        {
            if (_stopping) return;
            var before = _work;
            _work = Task.Run(async () =>
            {
                await before.ConfigureAwait(false);
                try
                {
                    if (!IsStopping) await work().ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // What is asked after this must still be done.
                    Note($"  ! {e.GetType().Name}: {e.Message}", e);
                }
            });
        }
    }

    private void Update(VoiceEngine engine)
    {
        bool broken, awake;
        EngineProblemKind? kind = null;
        lock (_gate)
        {
            // What an engine says while it stops is no news: it stops because the app ends, or another one takes its place.
            if (_stopping || engine != _engine || engine.State is EngineState.Stopping or EngineState.Stopped) return;
            // Looked at under the lock: when two threads bring news, the later one is what stays.
            var now = Look(engine);
            if (now == Now) return;
            // What it has changed itself is wanted by the user, also after a new start.
            if (now.HandsFree != Now.HandsFree) _wanted = _wanted with { HandsFree = now.HandsFree };
            if (now.IsBarShown != Now.IsBarShown && now.IsRunning) _wanted = _wanted with { IsBarShown = now.IsBarShown };
            broken = now.State == VoiceState.Broken && Now.State != VoiceState.Broken;
            // Not when another engine begins: that one is paused again as soon as it runs.
            awake = _pausedIn == engine && !now.IsPaused;
            _pausedIn = now.IsPaused ? engine : awake ? null : _pausedIn;
            if (now.State != Now.State && now.State is (VoiceState.Failed or VoiceState.Broken or VoiceState.CantHear)) kind = engine.Problem?.Kind;
            Now = now;
        }
        Bar?.Say(Now);
        if (awake)
        {
            // However it was woken up: the next time it can be asked to sleep in words.
            _waitsForMicrophone = false;
            Bar?.Change(w => w with { PausedByHand = false, WaitsFor = "" });
        }
        Changed?.Invoke();
        // Only what kind of problem: its words can have the name of a folder in them.
        if (kind is { } known) Errors.Add($"voice control: {known}");
        // "It has stopped" is to be true of all of it: the talk key belongs to the other programs again.
        if (broken) Do(() => engine.DisposeAsync().AsTask());
    }

    private VoiceNow Look(VoiceEngine engine)
    {
        var problem = engine.Problem;
        var state = engine.State switch
        {
            // With a new setting: the old one is tried next, and only when that fails too it is worth saying.
            EngineState.Failed => _restarting ? VoiceState.Starting : VoiceState.Failed,
            EngineState.Ready when problem is { Kind: EngineProblemKind.Stopped } => _restarting ? VoiceState.Starting : VoiceState.Broken,
            EngineState.Ready when problem is not null => VoiceState.CantHear,
            EngineState.Ready when engine.Paused => VoiceState.Paused,
            EngineState.Ready => VoiceState.Ready,
            _ => VoiceState.Starting,
        };
        return new VoiceNow(state, engine.TalkKeyName, state is VoiceState.Failed or VoiceState.CantHear or VoiceState.Broken ? Words(problem) : "", engine.Paused, Bar?.IsShown ?? engine.BarShown, engine.HandsFree, _restarting, _wentBack, engine.IsCameraShown, Bar is { HasFailed: true }) { Camera = engine.CameraOn };
    }

    // The engine's own words about a missing model name files and scripts, for whoever builds the app.
    private string Words(EngineProblem? problem) => problem switch
    {
        null => "",
        { Kind: EngineProblemKind.MissingModels } when AppFolders.IsInstalled || Models.CanDownload => Models.CanDownload ? "Its speech model is not on this PC. You can get it in Features." : "Its speech model is not on this PC. You can get it from a folder, for example on a USB stick.",
        _ => problem.Text,
    };

    private void Keep(string line)
    {
        lock (_lines)
        {
            _lines.Enqueue(line);
            while (_lines.Count > LinesKept) _lines.Dequeue();
        }
    }
}
