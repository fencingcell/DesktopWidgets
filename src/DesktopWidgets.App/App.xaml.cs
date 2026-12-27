using System.Windows;
using System.Windows.Threading;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Logging;

namespace DesktopWidgets.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private WidgetManager? _widgetManager;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, "Local\\DesktopWidgets_SingleInstance_Mutex", out var createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            _widgetManager = new WidgetManager();
            _widgetManager.Start();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Startup fatal error", ex);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _widgetManager?.Dispose();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Shutdown error", ex);
        }

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.Error("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLogger.Error("AppDomain.UnhandledException", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }
}
