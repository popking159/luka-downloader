using System.IO;
using System.Windows;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;

namespace LukaDownloader.App.Views;

public partial class BrowserSetupDialog : Window
{
    private readonly DownloadManager _manager;
    private readonly LocalBridgeServer _bridge;

    public BrowserSetupDialog(DownloadManager manager, LocalBridgeServer bridge)
    {
        InitializeComponent();
        _manager = manager;
        _bridge = bridge;

        BridgeStatusText.Text = bridge.IsRunning
            ? $"Local Bridge: ONLINE at http://127.0.0.1:{bridge.Port}"
            : "Local Bridge: OFFLINE";
        TokenBox.Text = manager.Settings.BridgeToken;
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(TokenBox.Text);
        BridgeStatusText.Text = "Token copied to clipboard!";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "extension"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "extension"))
        };
        var found = candidates.FirstOrDefault(Directory.Exists);
        if (found is not null)
        {
            WindowsIntegrationService.OpenFolder(found);
        }
        else
        {
            System.Windows.MessageBox.Show(this, "Extension folder not found next to executable.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
