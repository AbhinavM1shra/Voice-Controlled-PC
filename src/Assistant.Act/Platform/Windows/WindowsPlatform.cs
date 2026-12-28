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

    /// <param name="host">The program this runs in, when its own windows can be used by voice.</param>
    /// <param name="onlyIn">For tests: the name of the only process that anything may be done to; null: all.</param>
    public WindowsPlatform(ActTimings? timings = null, HostProgram? host = null, string? onlyIn = null)
    {
        _uia = new UiaThread(uiaTimeout: TimeSpan.FromSeconds(2), callWait: TimeSpan.FromSeconds(5));
        var actTimings = timings ?? new ActTimings();
        _overlay = new NumberOverlay();
        var manager = new Win32WindowManager(hasOwnWindows: host is not null);
        var pointer = new Win32Pointer();
        Platform = new ActPlatform(new UiaTree(_uia), manager, new Win32Input(actTimings.KeyGap), new ShellAppLauncher(), actTimings)
        {
            Overlay = _overlay,
            Host = host,
            Pointer = pointer,
            Grid = new MouseGrid(),
            Watch = new ScreenWatch(new WindowPicture(manager, pointer)),
        };
        if (onlyIn is null) return;
        Fence = new Fence(onlyIn, Platform.Windows);
        Platform = Fence.Around(Platform);
    }

    public ActPlatform Platform { get; }

    /// <summary>For tests: what keeps everything inside one program; null: nothing does.</summary>
    public Fence? Fence { get; }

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
