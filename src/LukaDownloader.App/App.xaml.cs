using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using LukaDownloader.App.Localization;
using LukaDownloader.App.Services;
using LukaDownloader.App.Views;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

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

        var previewIdx = Array.FindIndex(e.Args, a => a.Equals("--render-preview", StringComparison.OrdinalIgnoreCase));
        if (previewIdx >= 0 && previewIdx + 1 < e.Args.Length)
        {
            var code = await RenderThemePreviewsAsync(e.Args[previewIdx + 1]);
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

    private async Task<int> RenderThemePreviewsAsync(string outputDir)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_preview_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(outputDir);
            var store = new StateStore(tempDir);
            await using var manager = new DownloadManager(store);
            await manager.InitializeAsync();

            manager.AddDownload(new DownloadItem
            {
                Url = "https://example.com/ubuntu-24.04-desktop-amd64.iso",
                FileName = "ubuntu-24.04-desktop-amd64.iso",
                Category = "Compressed",
                TotalBytes = 5_800_000_000,
                DownloadedBytes = 3_940_000_000,
                SpeedBytesPerSec = 14_500_000,
                EtaSeconds = 128,
                ConnectionCount = 16,
                ActiveConnections = 16,
                Status = DownloadStatus.Downloading
            }, startNow: false);
            manager.GetAllItems()[0].Status = DownloadStatus.Downloading;

            manager.AddDownload(new DownloadItem
            {
                Url = "https://example.com/sample-4k-video.mp4",
                FileName = "sample-4k-video.mp4",
                Category = "Videos",
                TotalBytes = 420_000_000,
                DownloadedBytes = 420_000_000,
                Status = DownloadStatus.Completed
            }, startNow: false);
            manager.GetAllItems()[0].Status = DownloadStatus.Completed;

            manager.AddDownload(new DownloadItem
            {
                Url = "https://example.com/project-backup.7z",
                FileName = "project-backup.7z",
                Category = "Compressed",
                TotalBytes = 1_250_000_000,
                DownloadedBytes = 310_000_000,
                Status = DownloadStatus.Paused
            }, startNow: false);

            var mainWindow = new MainWindow(manager);
            mainWindow.Width = 1180;
            mainWindow.Height = 720;
            mainWindow.Left = -4000;
            mainWindow.Top = -4000;
            mainWindow.Show();

            foreach (var theme in ThemeService.AvailableThemes)
            {
                ThemeService.Apply(theme.Id);
                mainWindow.UpdateLayout();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(120);

                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)mainWindow.ActualWidth,
                    (int)mainWindow.ActualHeight,
                    96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(mainWindow);

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                await using var fs = File.Create(Path.Combine(outputDir, $"{theme.Id}.png"));
                encoder.Save(fs);
            }

            // Also render SettingsDialog (File Types & Folders tab) on MidnightNeon
            ThemeService.Apply("MidnightNeon");
            var settingsDlg = new SettingsDialog(manager, initialTab: 2)
            {
                Width = 780,
                Height = 680,
                Left = -4000,
                Top = -4000
            };
            settingsDlg.Show();
            settingsDlg.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(120);

            var srtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)settingsDlg.ActualWidth,
                (int)settingsDlg.ActualHeight,
                96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            srtb.Render(settingsDlg);
            var sEnc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            sEnc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(srtb));
            await using (var sfs = File.Create(Path.Combine(outputDir, "Settings_MidnightNeon.png")))
                sEnc.Save(sfs);

            settingsDlg.Close();
            Console.WriteLine("PREVIEWS OK");
            return 0;
        }
        catch (Exception ex)
        {
            LogCrash("RenderThemePreviews", ex);
            Console.Error.WriteLine($"PREVIEWS FAILED: {ex}");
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
