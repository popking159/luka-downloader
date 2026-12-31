using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using LukaDownloader.App.Localization;
using LukaDownloader.App.Services;
using LukaDownloader.App.Views;
using LukaDownloader.Core.Engine;

namespace LukaDownloader.App;

public partial class App : System.Windows.Application
{
    private SingleInstanceService? _singleInstance;
    private MainWindow? _mainWindow;

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    private static void LogCrash(string source, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LukaDownloader");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "crash.log");
            var entry = $"[{DateTimeOffset.Now:O}] ({source}){Environment.NewLine}{ex}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            File.AppendAllText(logPath, entry);
        }
        catch
        {
            // Ignore logging failures
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
        System.Windows.MessageBox.Show(
            $"Luka Downloader encountered an unexpected error:\n\n{e.Exception.Message}\n\nDetails were saved to %APPDATA%\\LukaDownloader\\crash.log",
            "Luka Downloader — Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        Shutdown(1);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        LogCrash("AppDomainUnhandledException", e.ExceptionObject as Exception);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            var code = await RunSelfTestAsync();
            Shutdown(code);
            return;
        }

        try
        {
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
        catch (Exception ex)
        {
            LogCrash("OnStartup", ex);
            System.Windows.MessageBox.Show(
                $"Luka Downloader failed to start:\n\n{ex.Message}\n\nDetails were saved to %APPDATA%\\LukaDownloader\\crash.log",
                "Luka Downloader — Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static async Task<int> RunSelfTestAsync()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_selftest_{Guid.NewGuid():N}");
        try
        {
            // Verify all 8 languages & RTL switching
            foreach (var lang in LocalizationService.SupportedLanguages)
            {
                LocalizationService.Instance.CurrentLanguage = lang.Code;
                if (LocalizationService.Instance["AppTitle"].Length == 0)
                    throw new InvalidOperationException($"Missing AppTitle translation for {lang.Code}");
            }
            LocalizationService.Instance.CurrentLanguage = "ar";
            if (LocalizationService.Instance.FlowDirection != System.Windows.FlowDirection.RightToLeft)
                throw new InvalidOperationException("Arabic RTL flow direction check failed.");
            LocalizationService.Instance.CurrentLanguage = "en";

            // Verify all 4 premium themes load cleanly
            foreach (var theme in ThemeService.AvailableThemes)
            {
                ThemeService.Apply(theme.Id);
            }
            ThemeService.Apply(ThemeService.DefaultThemeId);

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

            // Exercise WPF windows, embedded pack resources, and system tray icon creation
            using var tray = new SystemTrayService();
            var mainWindow = new MainWindow(manager);
            var addDlg = new AddDownloadDialog(manager);
            var settingsDlg = new SettingsDialog(manager);
            var aboutDlg = new AboutDialog(manager);
            var torrentWin = new TorrentInfoWindow(manager);
            _ = addDlg;
            _ = settingsDlg;
            _ = aboutDlg;
            _ = torrentWin;
            _ = mainWindow;

            bridge.Stop();
            Console.WriteLine("SELF-TEST OK");
            return 0;
        }
        catch (Exception ex)
        {
            LogCrash("SelfTest", ex);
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
