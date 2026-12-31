using System.Windows;
using System.Windows.Threading;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;

namespace LukaDownloader.App.Views;

public partial class BrowserSetupDialog : Window
{
    private readonly DownloadManager _manager;
    private readonly LocalBridgeServer _bridge;
    private readonly DispatcherTimer _statusTimer;

    public BrowserSetupDialog(DownloadManager manager, LocalBridgeServer bridge)
    {
        InitializeComponent();
        _manager = manager;
        _bridge = bridge;

        var extDir = BrowserExtensionService.SyncBridgeConfig(_bridge.IsRunning ? _bridge.Port : manager.Settings.BridgePort, manager.Settings.BridgeToken, manager.Settings.GetAllCapturedExtensions());
        ExtPathBox.Text = extDir ?? "Extension folder not found";
        TokenBox.Text = manager.Settings.BridgeToken;

        BuildBrowserButtons();
        RefreshConnectionStatus();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _statusTimer.Tick += (_, _) => RefreshConnectionStatus();
        _statusTimer.Start();
        Closed += (_, _) => _statusTimer.Stop();
    }

    private void BuildBrowserButtons()
    {
        BrowsersPanel.Children.Clear();
        var browsers = BrowserExtensionService.DetectInstalledBrowsers();
        if (browsers.Count == 0)
        {
            BrowsersPanel.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = "No supported browsers auto-detected. Use Copy Path / Open Folder below.",
                Foreground = TryFindResource("FgSecondary") as System.Windows.Media.Brush
            });
            return;
        }

        foreach (var browser in browsers)
        {
            var btn = new System.Windows.Controls.Button
            {
                Content = $"Connect {browser.Name}",
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(14, 7, 14, 7),
                Style = TryFindResource("AccentButton") as Style
            };
            btn.Click += (_, _) => OnConnectBrowserClicked(browser);
            BrowsersPanel.Children.Add(btn);
        }
    }

    private void OnConnectBrowserClicked(DetectedBrowser browser)
    {
        try
        {
            var port = _bridge.IsRunning ? _bridge.Port : _manager.Settings.BridgePort;
            var copiedPath = BrowserExtensionService.LaunchBrowserExtensionSetup(browser, port, _manager.Settings.BridgeToken, _manager.Settings.GetAllCapturedExtensions());
            ExtPathBox.Text = BrowserExtensionService.FindExtensionDirectory() ?? copiedPath;
            ActionHintText.Text = browser.IsFirefox
                ? $"Opened {browser.Name} and copied Firefox manifest path! Click 'Load Temporary Add-on', press Ctrl+V, then Enter."
                : $"Opened {browser.Name} and copied folder path! Turn on 'Developer mode' → click 'Load unpacked' → press Ctrl+V → Enter. Auto-paired ✓";
        }
        catch (Exception ex)
        {
            ActionHintText.Text = $"Could not launch {browser.Name}: {ex.Message}";
        }
    }

    private void RefreshConnectionStatus()
    {
        BridgeStatusText.Text = _bridge.IsRunning
            ? $"Local Bridge: ONLINE (127.0.0.1:{_bridge.Port})"
            : "Local Bridge: OFFLINE";

        if (_bridge.LastClientActivity is { } last && (DateTimeOffset.UtcNow - last).TotalMinutes < 10)
        {
            ExtensionStatusText.Foreground = TryFindResource("SuccessBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LimeGreen;
            ExtensionStatusText.Text = "● Extension Connected ✓";
        }
        else
        {
            ExtensionStatusText.Foreground = TryFindResource("FgMuted") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray;
            ExtensionStatusText.Text = "○ Waiting for extension...";
        }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        var path = ExtPathBox.Text;
        if (!string.IsNullOrWhiteSpace(path))
        {
            System.Windows.Clipboard.SetText(path);
            CopyPathBtn.Content = "Copied ✓";
        }
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(TokenBox.Text);
        CopyTokenBtn.Content = "Copied ✓";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var found = BrowserExtensionService.FindExtensionDirectory();
        if (found is not null)
        {
            BrowserExtensionService.SyncBridgeConfig(_bridge.IsRunning ? _bridge.Port : _manager.Settings.BridgePort, _manager.Settings.BridgeToken, _manager.Settings.GetAllCapturedExtensions());
            WindowsIntegrationService.OpenFolder(found);
        }
        else
        {
            System.Windows.MessageBox.Show(this, "Extension folder not found.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
