using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Assistant.App.Cards;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.SetUp;
using Assistant.App.Tray;
using Assistant.App.ViewModels;
using Assistant.Bar;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>
/// The real app: the main window, its icon near the clock, and voice control behind them. The window comes first, because
/// voice control takes a few seconds to start. Closing the window only hides it: the app ends with Quit in the icon's menu.
/// </summary>
internal sealed class LiveApp
{
    private readonly IVoice _voice;
    private readonly LiveSettings _settings;
    private readonly OneCopy? _copy;
    private readonly Action<bool> _end;
    private readonly MainWindow _window;
    private readonly TrayIcon _tray;
    private readonly WakeWatch _wake;
    private bool _quitting;
    private bool _sayingAnError;

    /// <param name="copy">Tells when the app is opened again.</param>
    /// <param name="end">Ends the program. False: the engine has not stopped in time, and the program has to end anyway.</param>
    public LiveApp(IVoice voice, LiveSettings settings, OneCopy? copy, Action<bool> end)
    {
        (_voice, _settings, _copy, _end) = (voice, settings, copy, end);
        _window = new MainWindow(new MainView(MainView.Home, Examples(), voice, settings));
        settings.Window?.Apply(_window, new Size(_window.MinWidth, _window.MinHeight));
        _window.ContentRendered += (_, _) => StartVoice();
        _window.Closing += (_, e) =>
        {
            if (_quitting) return;
            e.Cancel = true;
            Hide();
        };
        _tray = new TrayIcon(Open, Menu);
        State.PropertyChanged += (_, _) => ShowState();
        ShowState();
        Colors.Changed += OnColorsChanged;
        ColourOverlay();
        _wake = new WakeWatch(_voice.WokeUp);
        Application.Current.DispatcherUnhandledException += OnWindowError;
        Application.Current.SessionEnding += OnWindowsEnds;
#if DEBUG
        LinesWindow.Attach(_window, _voice);
#endif
        var ours = _window.Dispatcher;
        if (_copy is not null) _copy.Opened += () => ours.BeginInvoke(() =>
        {
            Open();
            _voice.Tell(AppNoteKind.AlreadyOpen);
        });
        _voice.OpenAsked += () => ours.BeginInvoke(Open);
        _voice.QuitAsked += () => ours.BeginInvoke(Quit);
        if (_voice.SetUp is { } people) people.Profile.Changed += () => ours.BeginInvoke(OnProfile);
        Updates.Changed += () => ours.BeginInvoke(OnUpdates);
        Updates.RestartAsked += RestartToUpdate;
        _voice.Removal.Asked += RemoveApp;
        _voice.Models.Changed += () => ours.BeginInvoke(OnModels);
        _voice.BarPressed += act => ours.BeginInvoke(() => OnBarPressed(act));
    }

    /// <summary>A button under something that the app has told on the bar.</summary>
    private void OnBarPressed(BarAct act)
    {
        if (_quitting) return;
        switch (act)
        {
            case BarAct.Restart: Updates.AskRestart(); break;
            case BarAct.Ok: Updates.ReadMessage(); break;
            case BarAct.Add: OpenAt("settings/03-features"); break;
        }
    }

    // ---- New versions ----------------------------------------------------------------------------------------

    private IUpdates Updates => _voice.Updates;

    private DispatcherTimer? _minute;
    private CardWindow? _card;
    private string? _toldOf, _toldMessage;
    private bool _restarting;

    internal CardWindow? Card => _card;

    /// <summary>So long after the start the app is there and works: a version that ends before that has not started.</summary>
    public TimeSpan UpAfter { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>"Updating…" stays so long on the bar before the bar goes, too.</summary>
    public TimeSpan ReadingTime { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The installer is removing the app, from Windows Settings: it has to end.</summary>
    public QuitSignal? Quits
    {
        init
        {
            if (value is not null) value.Asked += () => _window.Dispatcher.BeginInvoke(Quit);
        }
    }

    /// <summary>The user removes the app: everything stops as with Quit, and then the installer begins.</summary>
    private async void RemoveApp(bool keepsUser)
    {
        if (_quitting || _restarting) return;
        _restarting = true;
        while (_voice.IsBusy) await Task.Delay(100);
        if (_quitting) return;
        var stopped = Leave();
        var inTime = await Task.WhenAny(stopped, Task.Delay(LongestStop)) == stopped;
        if (!_voice.Removal.Begin(keepsUser)) Tell($"It could not be removed from here. In Windows Settings, under Apps, you can remove “{AppInfo.Name}”.");
        _end(inTime);
    }

    // Once, when there is a window or the icon.
    private void WatchUpdates()
    {
        if (_minute is not null) return;
        _minute = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => OnMinute(), _window.Dispatcher);
        _minute.Start();
        OnMinute();
        var up = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher) { Interval = UpAfter };
        up.Tick += (_, _) =>
        {
            up.Stop();
            if (_quitting) return;
            Updates.Started();
            TellWhatHappened();
        };
        up.Start();
    }

    private void OnMinute()
    {
        if (_quitting) return;
        _ = Updates.TickAsync();
        // Never in the way of something: the next minute will do.
        if (_setUp is null && _card is null && !_voice.IsBusy && Updates.Now is { State: UpdateState.Ready, Version: var version } && Updates.AsksToRestart()) ShowCard(UpdateCards.Restart(version, Updates.AskRestart, _settings.Shown.UpdateByItself.IsOn));
    }

    /// <summary>After an update: what is new, or that it had to go back.</summary>
    private void TellWhatHappened()
    {
        // Somebody who sets it up doesn't know the version before.
        if (_setUp is not null || MustSignIn) return;
        if (Updates.WentBackFrom is { } bad) ShowCard(UpdateCards.WentBack(AppInfo.Version, bad, "Save a report", SaveReport, Updates.Seen));
        else if (Updates.WhatsNew is { } news) ShowCard(UpdateCards.WhatsNew(AppInfo.Version, [UpdateCards.FreeUp, .. news], Updates.Seen));
    }

    private void SaveReport()
    {
        Updates.Seen();
        OpenAt("settings/10-updates");
    }

    private void ShowCard(CardViewModel card)
    {
        var window = _card = new CardWindow(card, wasAsked: false, _settings.Shown.IsBarAtBottom);
        window.Placed += at => _voice.KeepFree(at);
        window.Closed += (_, _) =>
        {
            _card = null;
            _voice.KeepFree(null);
        };
        Windows.Show(window);
    }

    // On the bar, with a button; and they stay on the page Updates and in the icon's menu.
    private void OnUpdates()
    {
        if (_quitting) return;
        if (Updates.Now is { State: UpdateState.Ready, Version: var version } && _toldOf != version)
        {
            _toldOf = version;
            _voice.Tell(AppNoteKind.UpdateReady, version!, UpdateWords.Help(Updates.Now, isOff: false, _settings.Shown.UpdateByItself.IsOn, DateTimeOffset.Now));
        }
        if (Updates.Message is { } message && _toldMessage != message.Id)
        {
            _toldMessage = message.Id;
            _voice.Tell(AppNoteKind.Message, message.Title, message.Text);
        }
    }

    private void OnModels()
    {
        if (_quitting || !_voice.Models.Of(ModelOf.Talking).IsHere) return;
        // The bar tells it once, and goes on counting while it does.
        if (((ModelOf[])[ModelOf.LongerRequests, ModelOf.LongerRequestsSmaller]).Select(_voice.Models.Of).FirstOrDefault(m => m is { IsHere: false, Getting.State: GetState.Running }) is { Getting: { } getting })
            _voice.Tell(AppNoteKind.Downloading, "longer requests", percent: (int)getting.Percent);
    }

    /// <summary>
    /// The user wants the new version now. First everything that is being said, done, typed or asked comes to its end; then the engine stops, with the
    /// microphone, the camera and the model server, and the settings are saved. Only then the installer begins: it waits until this program has ended.
    /// </summary>
    private async void RestartToUpdate()
    {
        if (_quitting || _restarting || Updates.Now is not { State: UpdateState.Ready, Version: var version }) return;
        _restarting = true;
        while (_voice.IsBusy) await Task.Delay(100);
        _voice.Tell(AppNoteKind.Updating, version!);
        await Task.Delay(ReadingTime);
        if (_quitting) return;
        var stopped = Leave();
        var inTime = await Task.WhenAny(stopped, Task.Delay(LongestStop)) == stopped;
        if (!Updates.InstallNow()) Updates.StartAgain();
        _end(inTime);
    }

    /// <summary>Set-up doesn't open by itself, also when it is not finished. For tests.</summary>
    public bool SkipsSetUp { get; init; }

    private SetUpWindow? _setUp;
    private bool _started, _wasOffered, _pausedAtTheDoor;

    internal SetUpWindow? SetUp => _setUp;

    private bool MustSignIn => _voice.SetUp is { Profile: { Exists: true, IsSignedIn: false } };

    private void StartVoice()
    {
        // This can come after a very quick Quit. Without a signed-in user it does not listen.
        if (_quitting || _started || MustSignIn && _voice.SetUp is { Progress.IsFinished: true }) return;
        _started = true;
        _voice.Start();
        WatchUpdates();
    }

    /// <summary>The set-up window has to be there, and not the main one: nobody is signed in, or set-up was never finished and is offered once.</summary>
    private SetUpFor? WantsSetUp => _voice.SetUp is not { } parts ? null
        : !parts.Progress.IsFinished && !SkipsSetUp && (!_wasOffered || MustSignIn) ? SetUpFor.Everything
        : MustSignIn ? SetUpFor.SignIn : null;

    private void OpenSetUp(SetUpFor why)
    {
        _wasOffered = true;
        var shell = _window.View.Shell;
        var model = new RealSetUp(shell.App, _voice, _settings, why);
        var window = _setUp = new SetUpWindow(new SetUpView(model.StartAt("set-up/01-welcome"), model));
        window.ContentRendered += (_, _) => StartVoice();
        window.Closing += (_, e) =>
        {
            if (_quitting || !MustSignIn) return;
            // Nobody has signed in, so the app stays closed. It is still there, near the clock.
            e.Cancel = true;
            window.Hide();
        };
        window.Closed += (_, _) =>
        {
            _setUp = null;
            if (!_quitting) Open();
        };
        window.Show();
        window.Activate();
    }

    /// <summary>Somebody has signed in or out.</summary>
    private void OnProfile()
    {
        if (_quitting) return;
        ShowState();
        if (!MustSignIn)
        {
            StartVoice();
            if (_pausedAtTheDoor) _voice.Pause(false);
            _pausedAtTheDoor = false;
            return;
        }
        if (_started && !_pausedAtTheDoor && !_voice.Now.IsPaused)
        {
            _pausedAtTheDoor = true;
            _voice.Pause(true);
        }
        if (_setUp is not null || !_window.IsVisible) return;
        RememberPlace();
        foreach (var onTop in _window.OwnedWindows.Cast<Window>().ToList()) onTop.Close();
        _window.Hide();
        Open();
    }

    /// <summary>The engine gets this long to stop.</summary>
    public TimeSpan LongestStop { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The same when Windows shuts down: it waits only a few seconds for any program.</summary>
    public TimeSpan LongestStopWithWindows { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How an error is shown. The tests put something else here, so that no message appears.</summary>
    internal static Action<string> Tell { get; set; } = words => MessageBox.Show(words, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);

    internal MainWindow Window => _window;

    private VoiceViewModel State => _window.View.Shell.Voice;

    private static ThemeManager Colors => ((App)Application.Current).Theme;

    /// <summary>
    /// Windows has started it: it listens, and no window is in the user's way. When somebody has to sign in, or set-up was never
    /// finished, that waits until the icon is clicked.
    /// </summary>
    public void StartInBackground()
    {
        // Nobody has signed in, and there is no window that would hold back what is said.
        if (!MustSignIn) StartVoice();
        WatchUpdates();
        _saysWhenReady = true;
        ShowState();
    }

    /// <summary>Windows has started it, and there is no window: once it listens, a message near the clock says so. Once for each start.</summary>
    private bool _saysWhenReady;

    private void SayWhenReady()
    {
        // As it is now, and not as the pages have it: those hear of it a moment later.
        var now = _voice.Now;
        if (!_saysWhenReady || now.State is VoiceState.Starting || now.IsRestarting) return;
        _saysWhenReady = false;
        // Whoever has opened the window meanwhile sees it there. What went wrong is on the icon and on the bar.
        if (_window.IsVisible || now.State != VoiceState.Ready) return;
        _tray.Say(now.HandsFree ? $"{AppInfo.Name} is ready. Just say what you need." : $"{AppInfo.Name} is ready. Hold {now.TalkKey} and say what you need.");
    }

    /// <summary>Shows the window, in front of all others.</summary>
    public void Open()
    {
        if (_quitting) return;
        if (_setUp is null && WantsSetUp is { } why) OpenSetUp(why);
        if (_setUp is { } setUp)
        {
            setUp.Show();
            if (setUp.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(setUp);
            (setUp.OwnedWindows.Cast<Window>().LastOrDefault(w => w.IsVisible) ?? setUp).Activate();
            return;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(_window);
        // While a window is open on top of it, that is the one that can be used.
        (_window.OwnedWindows.Cast<Window>().LastOrDefault(w => w.IsVisible) ?? _window).Activate();
    }

    /// <summary>
    /// Everything goes from the screen at once. The engine stops behind that, and then the app ends. The window's thread goes
    /// on meanwhile: the engine may just be reading one of our windows, and would wait for it.
    /// </summary>
    public async void Quit()
    {
        if (_quitting) return;
        var stopped = Leave();
        _end(await Task.WhenAny(stopped, Task.Delay(LongestStop)) == stopped);
    }

    /// <summary>Takes everything from the screen and begins to stop the rest; done when it has stopped.</summary>
    private Task Leave()
    {
        _quitting = true;
        _minute?.Stop();
        // It was up, however short that was.
        if (_window.IsVisible || _setUp is not null) Updates.Started();
        RememberPlace();
        // Whoever opens the app again from here on gets a new one.
        _copy?.Dispose();
        Colors.Changed -= OnColorsChanged;
        Application.Current.DispatcherUnhandledException -= OnWindowError;
        Application.Current.SessionEnding -= OnWindowsEnds;
        _wake.Dispose();
        _tray.Dispose();
        foreach (var window in Application.Current.Windows.Cast<Window>().ToList()) window.Hide();
        return Task.WhenAll(_voice.StopAsync(), _settings.Saved, Updates.Saved);
    }

    /// <summary>
    /// Windows shuts down, or the user signs out. When this returns the app ends, whatever is left: Windows takes the model server
    /// and the keyboard hook away with it. Until then the window's thread goes on, because the engine may need it to stop.
    /// </summary>
    internal void OnWindowsEnds(object sender, SessionEndingCancelEventArgs e)
    {
        if (_quitting) return;
        var stopped = Leave();
        var waiting = new DispatcherFrame();
        _ = Task.WhenAny(stopped, Task.Delay(LongestStopWithWindows)).ContinueWith(_ => waiting.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(waiting);
    }

    /// <summary>An error in a window: it is said, and voice goes on. Only one message at a time, because one error can bring many.</summary>
    private void OnWindowError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        _voice.Note($"  ! in a window: {e.Exception}", e.Exception);
        if (_sayingAnError) return;
        _sayingAnError = true;
        try
        {
            var voice = State.IsRunning ? $" {AppInfo.Name} is still on." : "";
            Tell($"Something went wrong in this window.{voice}{Environment.NewLine}{Environment.NewLine}{e.Exception.Message}");
        }
        finally
        {
            _sayingAnError = false;
        }
    }

    /// <summary>What the pages show that are not connected yet. The person in the design is not among it: nobody is signed in.</summary>
    private static PretendApp Examples()
    {
        var examples = new PretendApp();
        return examples;
    }

    private void RememberPlace()
    {
        if (_window.IsVisible) _settings.Window = WindowPlace.Of(_window);
    }

    private void Hide()
    {
        RememberPlace();
        _window.Hide();
        // Every time: a camera that goes on without a window is not what anybody expects (24 Dec 2026).
        if (_voice.Now.Camera == true)
        {
            _settings.KnowsTheIcon = true;
            _tray.Say($"{AppInfo.Name} is still on, and so is the camera. Quit it from its icon near the clock.");
            return;
        }
        if (_settings.KnowsTheIcon) return;
        _settings.KnowsTheIcon = true;
        _tray.Say($"{AppInfo.Name} is still {(State.HasFailed ? "open" : "on")}. Open or quit it from its icon near the clock.");
    }

    /// <summary>For the tests: Windows draws it.</summary>
    internal IReadOnlyList<TrayItem> MenuNow => Menu();

    private IReadOnlyList<TrayItem> Menu() =>
    [
        new("&Open", Open),
        new("&" + State.PauseName, () => State.PauseOrResume.Execute(null), State.IsRunning),
        new(State.BarName.Replace("bar", "&bar", StringComparison.Ordinal), () => State.ShowOrHideBar.Execute(null), State.IsRunning),
        .. _voice.Now.Camera is { } camera ? (TrayItem[])[new($"Turn the &camera {(camera ? "off" : "on")}", () => _voice.TurnCamera(!camera))] : [],
        // What the bar has said, with its button.
        .. Updates.Now.State == UpdateState.Ready ? (TrayItem[])[new($"&Restart to version {Updates.Now.Version}", Updates.AskRestart, !_restarting)] : [],
        .. Updates.Message is { } message ? (TrayItem[])[new($"O&K: {message.Title}", Updates.ReadMessage)] : [],
        .. NeedsFace ? (TrayItem[])[new("&Add face and hands", () => OpenAt("settings/03-features"))] : [],
        new("&Quit", Quit),
    ];

    /// <summary>It is on, and its models are not on this PC.</summary>
    private bool NeedsFace => _settings.Shown.FaceAndHands.IsOn && !_voice.Models.Of(ModelOf.FaceAndHands).IsHere;

    private void OpenAt(string page)
    {
        Open();
        _window.View.Shell.Open(page);
    }

    private void OnColorsChanged(object? sender, EventArgs e)
    {
        _tray.Draw();
        ColourOverlay();
    }

    /// <summary>What the engine draws over other apps, such as the numbers, has the colours of our windows.</summary>
    private void ColourOverlay()
    {
        _voice.SetOverlay(Colour("Brush.Overlay.Line"), Colour("Brush.Overlay.Halo"), Colour("Brush.Overlay.OnLine"));

        static Color Colour(string name) => ((SolidColorBrush)Application.Current.FindResource(name)).Color;
    }

    private void ShowState()
    {
        var (state, words) = State.Now.State switch
        {
            VoiceState.Ready => (TrayState.Listening, "listening"),
            VoiceState.Paused => (TrayState.Paused, "paused"),
            VoiceState.Starting => (TrayState.Paused, "starting…"),
            VoiceState.CantHear => (TrayState.Wrong, "it can’t hear you"),
            VoiceState.Broken => (TrayState.Wrong, "it has stopped"),
            _ => (TrayState.Wrong, "it didn’t start"),
        };
        // "Wake up", the icon's menu or a microphone that is back must not let anybody in who has not signed in.
        if (MustSignIn && _pausedAtTheDoor && State.Now is { State: VoiceState.Ready, IsPaused: false }) _voice.Pause(true);
        SayWhenReady();
        // It hasn't been started, or was paused, and would say so for ever.
        if (MustSignIn) (state, words) = (TrayState.Paused, "sign in to use it");
        _tray.Show(state, $"{AppInfo.Name}: {words}{(State.Now.Camera == true ? ", camera on" : "")}");
    }
}
