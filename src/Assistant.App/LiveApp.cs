using System.Windows;
using System.Windows.Threading;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.SetUp;
using Assistant.App.Tray;
using Assistant.App.ViewModels;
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
        _wake = new WakeWatch(_voice.WokeUp);
        Application.Current.DispatcherUnhandledException += OnWindowError;
        Application.Current.SessionEnding += OnWindowsEnds;
#if DEBUG
        LinesWindow.Attach(_window, _voice);
#endif
        var ours = _window.Dispatcher;
        if (_copy is not null) _copy.Opened += () => ours.BeginInvoke(Open);
        _voice.OpenAsked += () => ours.BeginInvoke(Open);
        if (_voice.SetUp is { } people) people.Profile.Changed += () => ours.BeginInvoke(OnProfile);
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
        RememberPlace();
        // Whoever opens the app again from here on gets a new one.
        _copy?.Dispose();
        Colors.Changed -= OnColorsChanged;
        Application.Current.DispatcherUnhandledException -= OnWindowError;
        Application.Current.SessionEnding -= OnWindowsEnds;
        _wake.Dispose();
        _tray.Dispose();
        foreach (var window in Application.Current.Windows.Cast<Window>().ToList()) window.Hide();
        return Task.WhenAll(_voice.StopAsync(), _settings.Saved);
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
        if (_settings.KnowsTheIcon) return;
        _settings.KnowsTheIcon = true;
        _tray.Say($"{AppInfo.Name} is still {(State.HasFailed ? "open" : "on")}. Open or quit it from its icon near the clock.");
    }

    private IReadOnlyList<TrayItem> Menu() =>
    [
        new("&Open", Open),
        new("&" + State.PauseName, () => State.PauseOrResume.Execute(null), State.IsRunning),
        new(State.BarName.Replace("bar", "&bar", StringComparison.Ordinal), () => State.ShowOrHideBar.Execute(null), State.IsRunning),
        new("&Quit", Quit),
    ];

    private void OnColorsChanged(object? sender, EventArgs e) => _tray.Draw();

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
        // It hasn't been started, or was paused, and would say so for ever.
        if (MustSignIn) (state, words) = (TrayState.Paused, "sign in to use it");
        _tray.Show(state, $"{AppInfo.Name}: {words}");
    }
}
