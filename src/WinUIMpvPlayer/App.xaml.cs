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
        var cmdArgs = Environment.GetCommandLineArgs();
        var initialFiles = cmdArgs
            .Skip(1)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .ToArray();

        _mainWindow = new MainWindow(initialFiles);
        _mainWindow.Activate();
        AppLogger.Info($"MainWindow activated (args={initialFiles.Length}).");
    }
}
