namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The real platform: UI Automation on its own thread (2 s connection and transaction timeouts),
/// Win32 through CsWin32, FlaUI keyboard, shell launcher. Dispose to stop the UIA thread.
/// </summary>
public sealed class WindowsPlatform : IDisposable
{
    private readonly UiaThread _uia;

    public WindowsPlatform(ActTimings? timings = null)
    {
        _uia = new UiaThread(uiaTimeout: TimeSpan.FromSeconds(2), callWait: TimeSpan.FromSeconds(5));
        Platform = new ActPlatform(new UiaTree(_uia), new Win32WindowManager(), new Win32Input(), new ShellAppLauncher(), timings ?? new ActTimings());
    }

    public ActPlatform Platform { get; }

    public void Dispose() => _uia.Dispose();
}
