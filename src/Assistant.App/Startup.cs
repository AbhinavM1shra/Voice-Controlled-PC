namespace Assistant.App;

/// <summary>Where the program starts.</summary>
public static class Startup
{
    [STAThread]
    public static int Main()
    {
        var app = new App();
        app.Load();
        app.Theme.FollowWindows();
        return app.Run(new MainWindow());
    }
}
