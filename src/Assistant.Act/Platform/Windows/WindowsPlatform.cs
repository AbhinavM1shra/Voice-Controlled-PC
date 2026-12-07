namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The real platform: UI Automation on its own thread (2 s connection and transaction timeouts),
/// Win32 through CsWin32, paced SendInput keyboard, shell launcher. Dispose to stop the UIA thread.
/// </summary>
public sealed class WindowsPlatform : IDisposable
{
    private readonly UiaThread _uia;

    public WindowsPlatform(ActTimings? timings = null)
    {
        _uia = new UiaThread(uiaTimeout: TimeSpan.FromSeconds(2), callWait: TimeSpan.FromSeconds(5));
        var actTimings = timings ?? new ActTimings();
        Platform = new ActPlatform(new UiaTree(_uia), new Win32WindowManager(), new Win32Input(actTimings.KeyGap), new ShellAppLauncher(), actTimings);
    }

    public ActPlatform Platform { get; }

    /// <summary>The UI Automation thread, for <see cref="LiveScreenModel"/>.</summary>
    internal UiaThread Uia => _uia;

    public void Dispose() => _uia.Dispose();
}
