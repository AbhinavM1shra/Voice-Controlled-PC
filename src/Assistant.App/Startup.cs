using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>Where the program starts.</summary>
public static class Startup
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First of all: the installer starts the program with options of its own. Velopack would do what they say in any copy, also in one that
        // nobody has installed, and "remove everything" must not work there.
        if (OwnPlaces.IsInstalled) Installer.Of(args).Run();
        else if (Installer.IsForInstaller(args)) return 0;
        var options = Options.Parse(args);
        if (options.Error is not null)
        {
            Say(options.Error + Environment.NewLine + Environment.NewLine + Options.Help);
            return 2;
        }

        OneCopy? copy = null;
        RealVoice? voice = null;
        SettingsFile? settings = null;
        if (options is { Screen: null, Pictures: null, Pretend: false })
        {
            // Before anything is loaded, so that opening it a second time shows the window at once.
            copy = options.Beside ? null : OneCopy.First();
            if (copy is null && !options.Beside) return 0;
            var folder = OwnPlaces.Use(options.UserFolder);
            settings = SettingsFile.Open(options.Settings ?? Path.Combine(folder, SettingsFile.Name));
            // Before anything else is made: another version may take over.
            RealUpdates? updates = null;
            // Not next to another copy: the installer would end that one.
            if (OwnPlaces.IsInstalled && !options.Beside)
            {
                updates = RealUpdates.OfThisCopy(options.UpdatesFrom, args, out var goBackTo);
                if (RealUpdates.GoesToAnother(updates, settings.Start.Updates.ByThemselves, goBackTo)) return 0;
            }
            if (options.ModelsFrom is { } from) RealVoice.DownloadFrom(from);
            voice = RealVoice.Create(settings.Start.Voice, act: !options.NoAct, startModelServer: !options.NoModelServer, folder, settings.Location, options.Play, options.PlayRound, options.Beside, updates,
                new OwnBar(settings.Start), options.PlayNew, options.OnlyIn);
            if (voice.WhyNot is { } why)
            {
                copy?.Dispose();
                MessageBox.Show(why, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                return 1;
            }
        }

        var app = new App();
        app.Load(settings?.Start.Appearance ?? Appearance.Windows);

        if (options.Pictures is not null)
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var count = Pictures.Save(options.Only?.Split(',') is { } only ? [.. ScreenList.All.Where(s => only.Any(o => s.Name.StartsWith(o, StringComparison.Ordinal)))] : ScreenList.All, app.Theme, options.Pictures, options.Percent, Say);
            Say($"{count} pictures in {Path.GetFullPath(options.Pictures)}");
            return 0;
        }

        app.Theme.FollowWindows();
        if (options.Screen is { } screen) return app.Run(Open(screen));
        if (options.Pretend) return app.Run(new MainWindow(new MainView()));

        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        System.Runtime.ExceptionServices.ExceptionHandling.SetUnhandledExceptionHandler(e =>
        {
            voice!.OnError(e);
            return true;
        });
        // Until the program has ended: then the installer goes on.
        using var quits = OwnPlaces.IsInstalled && !options.Beside ? QuitSignal.Listen(AppInfo.Id) : null;
        var live = new LiveApp(voice!, new LiveSettings(settings!, voice!), copy, stopped =>
        {
            // Windows ends the model server with this process, however it ends (SlmServer's job).
            if (stopped) app.Shutdown();
            else Process.GetCurrentProcess().Kill();
        }) { SkipsSetUp = options.SkipSetUp, Quits = quits };
        if (options.InBackground) live.StartInBackground();
        else live.Open();
        app.Run();
        if (voice!.WhyStopped is { } broke)
        {
            Say($"Stopped: {broke}.");
            Environment.Exit(3);
        }
        // Also when something in the engine has left a thread behind.
        Environment.Exit(0);
        return 0;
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
