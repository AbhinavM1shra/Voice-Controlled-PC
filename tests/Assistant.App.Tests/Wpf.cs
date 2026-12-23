using System.Windows;
using System.Windows.Threading;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>One thread with the app's resources loaded. WPF objects belong to the thread that made them, so every test runs its WPF part here.</summary>
internal static class Wpf
{
    private static readonly Lazy<Dispatcher> Ui = new(Start);

    public static App App { get; private set; } = null!;

    public static void Run(Action test) => Ui.Value.Invoke(test);

    public static T Run<T>(Func<T> test) => Ui.Value.Invoke(test);

    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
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
}
