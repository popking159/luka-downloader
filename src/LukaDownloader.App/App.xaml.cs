using System.IO;
using System.Net.Http;
using System.Windows;
using LukaDownloader.App.Localization;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;

namespace LukaDownloader.App;

public partial class App : System.Windows.Application
{
    private SingleInstanceService? _singleInstance;
    private MainWindow? _mainWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            var code = await RunSelfTestAsync();
            Shutdown(code);
            return;
        }

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.Acquire())
        {
            await SingleInstanceService.ForwardArgsAsync(e.Args);
            Shutdown(0);
            return;
        }

        var store = new StateStore();
        var manager = new DownloadManager(store);
        await manager.InitializeAsync();

        LocalizationService.Instance.CurrentLanguage = manager.Settings.Language;
        ThemeService.Apply(manager.Settings.Theme);

        _mainWindow = new MainWindow(manager);
        MainWindow = _mainWindow;
        _singleInstance.ArgumentsReceived += args =>
        {
            Dispatcher.Invoke(() =>
            {
                _mainWindow.RestoreFromTray();
                _mainWindow.HandleCliArguments(args);
            });
        };

        var startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
            _mainWindow.Show();

        if (e.Args.Length > 0)
            _mainWindow.HandleCliArguments(e.Args);
    }

    private static async Task<int> RunSelfTestAsync()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_selftest_{Guid.NewGuid():N}");
        try
        {
            // Verify localization & both theme dictionaries load cleanly
            LocalizationService.Instance.CurrentLanguage = "ar";
            if (LocalizationService.Instance.FlowDirection != System.Windows.FlowDirection.RightToLeft)
                throw new InvalidOperationException("Arabic RTL flow direction check failed.");
            LocalizationService.Instance.CurrentLanguage = "en";

            ThemeService.Apply("Light");
            ThemeService.Apply("Dark");

            // Verify core StateStore, DownloadManager, and LocalBridgeServer
            var store = new StateStore(tempDir);
            await using var manager = new DownloadManager(store);
            await manager.InitializeAsync();

            using var bridge = new LocalBridgeServer(manager, () => manager.Settings.BridgeToken);
            bridge.Start(0);

            using var http = new HttpClient();
            var health = await http.GetStringAsync($"http://127.0.0.1:{bridge.Port}/health");
            if (!health.Contains("Luka Downloader", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unexpected health payload: {health}");

            bridge.Stop();
            Console.WriteLine("SELF-TEST OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SELF-TEST FAILED: {ex}");
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
