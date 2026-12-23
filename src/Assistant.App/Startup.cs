using System.Runtime.InteropServices;
using System.Windows;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.App.SetUp;

namespace Assistant.App;

/// <summary>Where the program starts.</summary>
public static class Startup
{
    [STAThread]
    public static int Main(string[] args)
    {
        var options = Options.Parse(args);
        if (options.Error is not null)
        {
            Say(options.Error + Environment.NewLine + Environment.NewLine + Options.Help);
            return 2;
        }

        var app = new App();
        app.Load();

        if (options.Pictures is not null)
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var count = Pictures.Save(ScreenList.All, app.Theme, options.Pictures, options.Percent, Say);
            Say($"{count} pictures in {Path.GetFullPath(options.Pictures)}");
            return 0;
        }

        app.Theme.FollowWindows();
        if (options.Screen is { } screen) return app.Run(Open(screen));
        if (options.Pretend) return app.Run(new MainWindow(new MainView()));

        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        new LiveApp(app, RealVoice.Create(act: !options.NoAct, startModelServer: !options.NoModelServer)).Open();
        return app.Run();
    }

    private static Window Open(Screen screen) => screen.Draw!() switch
    {
        MainView view => new MainWindow(view),
        DialogView view => new DialogWindow(screen.Name, view),
        SetUpView view => new SetUpWindow(view),
        var sheet => new SheetWindow(screen, sheet),
    };

    // A window program has no console of its own: use the one it was started from.
    private static void Say(string text)
    {
        if (GetStdHandle(StandardOutput) is 0 or -1) AttachConsole(ParentProcess);
        Console.WriteLine(text);
    }

    private const int StandardOutput = -11, ParentProcess = -1;

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int process);
}
