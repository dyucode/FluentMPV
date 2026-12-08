using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using WinUIMpvPlayer.Core;
using WinUIMpvPlayer.UI;

namespace WinUIMpvPlayer;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WinUI Application lifecycle disposes _singleInstance in MainWindow.Closed.")]
public partial class App : Application
{
    private MainWindow? _mainWindow;
    private SingleInstanceManager? _singleInstance;

    public App()
    {
        InitializeComponent();
        CrashDiagnostics.InstallNativeCrashHandler();

        UnhandledException += (_, e) =>
        {
            AppLogger.Error("Unhandled UI exception", e.Exception);
            CrashDiagnostics.WriteManagedCrashReport("WinUI.UnhandledException", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            AppLogger.Error("AppDomain unhandled exception", ex);
            CrashDiagnostics.WriteManagedCrashReport("AppDomain.UnhandledException", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLogger.Error("Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var rawArgs = Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .ToList();

        // §6.2 Handle packaged MSIX FileTypeAssociation activation (Explorer double-click / Open With)
        try
        {
            var activated = AppInstance.GetCurrent().GetActivatedEventArgs();
            if (activated.Kind == ExtendedActivationKind.File &&
                activated.Data is IFileActivatedEventArgs fileArgs)
            {
                foreach (var item in fileArgs.Files.OfType<StorageFile>())
                {
                    StoreSandboxAccess.RememberStorageItem(item);
                    if (!string.IsNullOrWhiteSpace(item.Path) &&
                        !rawArgs.Contains(item.Path, StringComparer.OrdinalIgnoreCase))
                    {
                        rawArgs.Add(item.Path);
                    }
                }
            }
        }
        catch
        {
            // Unpackaged launch may not have packaged activation context; CLI rawArgs are used directly
        }

        if (rawArgs.Any(a => string.Equals(a, "--debug", StringComparison.OrdinalIgnoreCase)))
        {
            CrashDiagnostics.IsDebugModeEnabled = true;
            CrashDiagnostics.RecordBreadcrumb("APP", "INFO", "Hidden Debug Mode activated via --debug CLI flag.");
        }

        string? stressTestDir = null;
        for (int i = 0; i < rawArgs.Count; i++)
        {
            if (string.Equals(rawArgs[i], "--stress-test", StringComparison.OrdinalIgnoreCase) && i + 1 < rawArgs.Count)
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

        var forwardArgs = rawArgs.ToArray();
        var allowSingleInstance = AppSettingsStore.ReadSingleInstancePreference();
        if (allowSingleInstance)
        {
            _singleInstance = new SingleInstanceManager();
            var isPrimary = _singleInstance.TryInitializeAsPrimary(forwardArgs, remoteArgs =>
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
        }

        var initialFiles = rawArgs
            .Where(a => !string.Equals(a, "--new-window", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(a, "--debug", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        AppLogger.Info("Application launched (primary instance).");
        _mainWindow = new MainWindow(initialFiles);
        _mainWindow.Closed += (_, _) => _singleInstance?.Dispose();
        _mainWindow.Activate();
        AppLogger.Info($"MainWindow activated (args={initialFiles.Length}).");
    }
}
