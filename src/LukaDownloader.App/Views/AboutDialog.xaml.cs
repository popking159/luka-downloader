using System.Windows;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;

namespace LukaDownloader.App.Views;

public partial class AboutDialog : Window
{
    private readonly DownloadManager _manager;

    public AboutDialog(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;
        VersionText.Text = $"Version {SelfUpdater.CurrentVersion}";
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = "Checking GitHub Releases...";
        try
        {
            var updater = new SelfUpdater();
            var res = await updater.CheckForUpdatesAsync(_manager.Settings);
            if (res.UpdateAvailable)
            {
                var answer = System.Windows.MessageBox.Show(
                    this,
                    $"Luka Downloader v{res.LatestVersion} is available. Download and install now?",
                    "Update Available",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (answer == MessageBoxResult.Yes && !string.IsNullOrWhiteSpace(res.InstallerUrl))
                {
                    await updater.DownloadAndLaunchInstallerAsync(res, _manager.Settings);
                }
                UpdateStatusText.Text = $"Update available: v{res.LatestVersion}";
            }
            else
            {
                UpdateStatusText.Text = "You are running the latest version!";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Could not check updates: {ex.Message}";
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void GitHub_Click(object sender, RoutedEventArgs e)
    {
        WindowsIntegrationService.OpenUrl("https://github.com/popking159/luka-downloader");
    }
}
