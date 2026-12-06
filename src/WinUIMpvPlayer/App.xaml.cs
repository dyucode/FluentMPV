using Microsoft.UI.Xaml;
using WinUIMpvPlayer.Core;
using WinUIMpvPlayer.UI;

namespace WinUIMpvPlayer;

public partial class App : Application
{
    private MainWindow? _mainWindow;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLogger.Error("Unhandled UI exception", e.Exception);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppLogger.Info("Application launched.");
        string? initialFile = null;
        var cmdArgs = Environment.GetCommandLineArgs();
        if (cmdArgs.Length > 1 && !string.IsNullOrWhiteSpace(cmdArgs[1]))
        {
            initialFile = cmdArgs[1];
        }

        _mainWindow = new MainWindow(initialFile);
        _mainWindow.Activate();
        AppLogger.Info("MainWindow activated.");
    }
}
