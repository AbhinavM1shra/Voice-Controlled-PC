namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The real platform: UI Automation on its own thread (2 s connection and transaction timeouts),
/// Win32 through CsWin32, paced SendInput keyboard, shell launcher, and the numbers overlay (16 Dec
/// 2026). Dispose to stop the UIA thread and the overlay's thread.
/// </summary>
public sealed class WindowsPlatform : IDisposable
{
    private readonly UiaThread _uia;
    private readonly NumberOverlay _overlay;

    public WindowsPlatform(ActTimings? timings = null)
    {
        _uia = new UiaThread(uiaTimeout: TimeSpan.FromSeconds(2), callWait: TimeSpan.FromSeconds(5));
        var actTimings = timings ?? new ActTimings();
        _overlay = new NumberOverlay();
        var manager = new Win32WindowManager();
        var pointer = new Win32Pointer();
        Platform = new ActPlatform(new UiaTree(_uia), manager, new Win32Input(actTimings.KeyGap), new ShellAppLauncher(), actTimings)
        {
            Overlay = _overlay,
            Pointer = pointer,
            Grid = new MouseGrid(),
            Watch = new ScreenWatch(new WindowPicture(manager, pointer)),
        };
    }

    public ActPlatform Platform { get; }

    /// <summary>The UI Automation thread, for <see cref="LiveScreenModel"/>.</summary>
    internal UiaThread Uia => _uia;

    /// <summary>The numbers overlay, for its drawing time on the console.</summary>
    public NumberOverlay Overlay => _overlay;

    public void Dispose()
    {
        _overlay.Dispose();
        _uia.Dispose();
    }
}
