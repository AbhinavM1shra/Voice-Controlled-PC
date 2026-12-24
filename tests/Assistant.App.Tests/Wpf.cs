using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Assistant.Theme;

// They all share the one thread below. While a test there waits for the window, WPF runs what else is waiting for that
// thread: another class's test then starts in the middle of the first one, and swaps the colours under it.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Assistant.App.Tests;

/// <summary>One thread with the app's resources loaded. WPF objects belong to the thread that made them, so every test runs its WPF part here.</summary>
internal static class Wpf
{
    private static readonly Lazy<Dispatcher> Ui = new(Start);

    public static App App { get; private set; } = null!;

    /// <summary>Before any test: a window on top would wait for somebody to close it. A test that opens one says what to do with it.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void NoWaiting() => Windows.ShowOnTop = window => throw new InvalidOperationException($"\"{window.Title}\" was opened on top, and nobody would close it.");

    public static void Run(Action test) => Ui.Value.Invoke(test);

    public static T Run<T>(Func<T> test) => Ui.Value.Invoke(test);

    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                MoveToHiddenDesktop();
                // Nobody looks at it, and setting up the graphics chip for each window takes longer than drawing it.
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                // Closing a test's window must not end the app for the tests after it.
                App = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                App.Load(Appearance.Light);
                ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception e)
            {
                ready.SetException(e);
                return;
            }
            Dispatcher.Run();
        }) { IsBackground = true, Name = "WPF tests" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// The tests open real windows and give them the keyboard. On a Windows desktop of their own they do that out of sight,
    /// and without taking the keyboard from whoever uses this PC.
    /// </summary>
    internal static void MoveToHiddenDesktop()
    {
        const uint everything = 0x10000000;
        // The status bar has a thread of its own and comes to the same one.
        var desktop = CreateDesktopW($"assistant-app-tests-{Environment.ProcessId}", null, 0, 0, everything, 0);
        // .NET has made a hidden window for COM on this thread already, and a thread with a window can't move.
        CoUninitialize();
        var moved = desktop != 0 && SetThreadDesktop(desktop);
        Marshal.ThrowExceptionForHR(CoInitializeEx(0, 2));
        if (!moved) throw new InvalidOperationException("The tests could not get a Windows desktop of their own.");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateDesktopW(string name, string? device, nint mode, int flags, uint access, nint security);

    [DllImport("user32.dll")]
    private static extern bool SetThreadDesktop(nint desktop);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, int kind);
}
