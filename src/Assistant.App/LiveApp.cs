using System.Diagnostics;
using System.Windows;
using Assistant.App.Engine;
using Assistant.App.Pretend;

namespace Assistant.App;

/// <summary>
/// The real app: the main window, and voice control behind it. The window comes first, because voice control takes a few
/// seconds to start.
/// </summary>
internal sealed class LiveApp
{
    /// <summary>The app ends after this long, also when the engine has not stopped by then.</summary>
    private static readonly TimeSpan LongestStop = TimeSpan.FromSeconds(10);

    private readonly App _app;
    private readonly RealVoice _voice;
    private readonly MainWindow _window;
    private bool _quitting;

    public LiveApp(App app, RealVoice voice)
    {
        (_app, _voice) = (app, voice);
        _window = new MainWindow(new MainView(MainView.Home, new PretendApp(), voice));
        _window.ContentRendered += (_, _) => _voice.Start();
        _window.Closed += (_, _) => Quit();
    }

    public void Open() => _window.Show();

    /// <summary>
    /// Stops the engine, and then the app ends. The window's thread goes on meanwhile: the engine may just be reading one of
    /// our windows, and would wait for it.
    /// </summary>
    private async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        var stopped = _voice.StopAsync();
        // Windows ends the model server with this process, however it ends (SlmServer's job).
        if (await Task.WhenAny(stopped, Task.Delay(LongestStop)) != stopped) Process.GetCurrentProcess().Kill();
        _app.Shutdown();
    }
}
