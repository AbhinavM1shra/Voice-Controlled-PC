using System.Windows;
using Assistant.App.Engine;
using Assistant.App.Pretend;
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
    private readonly OneCopy? _copy;
    private readonly Action<bool> _end;
    private readonly MainWindow _window;
    private readonly TrayIcon _tray;
    private bool _hasSaidWhereItIs;
    private bool _quitting;

    /// <param name="copy">Tells when the app is opened again.</param>
    /// <param name="end">Ends the program. False: the engine has not stopped in time, and the program has to end anyway.</param>
    public LiveApp(IVoice voice, OneCopy? copy, Action<bool> end)
    {
        (_voice, _copy, _end) = (voice, copy, end);
        _window = new MainWindow(new MainView(MainView.Home, new PretendApp(), voice));
        _window.ContentRendered += (_, _) => _voice.Start();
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
        var ours = _window.Dispatcher;
        if (_copy is not null) _copy.Opened += () => ours.BeginInvoke(Open);
    }

    /// <summary>The engine gets this long to stop.</summary>
    public TimeSpan LongestStop { get; init; } = TimeSpan.FromSeconds(10);

    internal MainWindow Window => _window;

    private VoiceViewModel State => _window.View.Shell.Voice;

    private static ThemeManager Colors => ((App)Application.Current).Theme;

    /// <summary>Shows the window, in front of all others.</summary>
    public void Open()
    {
        if (_quitting) return;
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
        _quitting = true;
        // Whoever opens the app again from here on gets a new one.
        _copy?.Dispose();
        Colors.Changed -= OnColorsChanged;
        _tray.Dispose();
        foreach (var window in Application.Current.Windows.Cast<Window>().ToList()) window.Hide();
        var stopped = _voice.StopAsync();
        _end(await Task.WhenAny(stopped, Task.Delay(LongestStop)) == stopped);
    }

    private void Hide()
    {
        _window.Hide();
        if (_hasSaidWhereItIs) return;
        _hasSaidWhereItIs = true;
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
            _ => (TrayState.Wrong, "it didn’t start"),
        };
        _tray.Show(state, $"{AppInfo.Name}: {words}");
    }
}
