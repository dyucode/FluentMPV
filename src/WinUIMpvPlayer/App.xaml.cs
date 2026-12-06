using Microsoft.UI.Xaml;
using WinUIMpvPlayer.Core;
using WinUIMpvPlayer.UI;

namespace WinUIMpvPlayer;

public partial class App : Application
{
    private MainWindow? _mainWindow;
    private SingleInstanceManager? _singleInstance;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLogger.Error("Unhandled UI exception", e.Exception);
            // Keep player alive on recoverable WinUI layout/flyout hiccups
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppLogger.Error("AppDomain unhandled exception", e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLogger.Error("Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var rawArgs = Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .ToArray();

        string? stressTestDir = null;
        for (int i = 0; i < rawArgs.Length; i++)
        {
            if (string.Equals(rawArgs[i], "--stress-test", StringComparison.OrdinalIgnoreCase) && i + 1 < rawArgs.Length)
            {
                stressTestDir = rawArgs[i + 1];
                break;
            }
        }

        if (stressTestDir != null)
        {
            AppLogger.Info($"Application launched in automated GUI stress-test mode (dir={stressTestDir}).");
            _mainWindow = new MainWindow(Array.Empty<string>(), stressTestDir);
            _mainWindow.Activate();
            return;
        }

        _singleInstance = new SingleInstanceManager();
        var isPrimary = _singleInstance.TryInitializeAsPrimary(rawArgs, remoteArgs =>
        {
            _mainWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                _mainWindow.HandleExternalActivation(remoteArgs);
            });
        });

        if (!isPrimary)
        {
            AppLogger.Info("Forwarded launch arguments to existing FluentMPV instance. Exiting secondary process.");
            _singleInstance.Dispose();
            Environment.Exit(0);
            return;
        }

        var initialFiles = rawArgs
            .Where(a => !string.Equals(a, "--new-window", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        AppLogger.Info("Application launched (primary instance).");
        _mainWindow = new MainWindow(initialFiles);
        _mainWindow.Closed += (_, _) => _singleInstance?.Dispose();
        _mainWindow.Activate();
        AppLogger.Info($"MainWindow activated (args={initialFiles.Length}).");
    }
}
