using System.Windows;
using System.Windows.Threading;

namespace VoicePc.Bar;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        BarOptions options;
        try
        {
            options = BarOptions.Parse(args);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            MessageBox.Show($"{ex.Message}\n\n{BarOptions.Usage}", "vpc-bar", MessageBoxButton.OK, MessageBoxImage.Error);
            return 2;
        }
        if (options.Help)
        {
            MessageBox.Show(BarOptions.Usage, "vpc-bar", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var controller = new BarController(options, app);
        app.DispatcherUnhandledException += (object sender, DispatcherUnhandledExceptionEventArgs e) =>
        {
            controller.ReportCrash(e.Exception);
            e.Handled = true;
        };
        app.Startup += (_, _) => controller.Show();
        return app.Run();
    }
}
