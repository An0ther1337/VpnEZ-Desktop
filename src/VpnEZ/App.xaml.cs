using System.Windows;

namespace VpnEZ;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogToMainWindow(args.Exception);
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogToMainWindow(args.Exception);
            args.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogToMainWindow(ex);
        };
    }

    private void LogToMainWindow(Exception ex)
    {
        try
        {

            Dispatcher?.Invoke(() =>
            {
                if (MainWindow is MainWindow main)
                    main.LogException(ex);
            });
        }
        catch
        {

        }
    }
}
