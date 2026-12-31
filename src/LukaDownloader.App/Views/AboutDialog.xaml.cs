using System.Windows;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;

namespace LukaDownloader.App.Views;

public partial class AboutDialog : Window
{
    private const string RepoUrl = "https://github.com/popking159/luka-downloader";

    private readonly DownloadManager _manager;
    private readonly Action? _onBeforeInstallExit;
    private UpdateCheckResult? _latestResult;
    private CancellationTokenSource? _updateCts;

    public AboutDialog(
        DownloadManager manager,
        bool autoCheckOnOpen = false,
        Action? onBeforeInstallExit = null,
        UpdateCheckResult? preloadedUpdate = null)
    {
        InitializeComponent();
        _manager = manager;
        _onBeforeInstallExit = onBeforeInstallExit;

        VersionText.Text = $"Version {SelfUpdater.CurrentVersion}";
        EnvInfoText.Text = BuildEnvironmentSummary();

        if (preloadedUpdate is not null)
        {
            DisplayUpdateResult(preloadedUpdate);
        }
        else if (autoCheckOnOpen)
        {
            Loaded += async (_, _) => await RunUpdateCheckAsync();
        }

        Closed += (_, _) =>
        {
            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = null;
        };
    }

    private string BuildEnvironmentSummary()
    {
        var tools = _manager.Tools.GetStatus();
        return
            $".NET {Environment.Version}  |  {Environment.OSVersion}  |  Bridge Port: {_manager.Settings.BridgePort}\n" +
            $"Tools: yt-dlp={(tools.YtDlpInstalled ? "OK" : "Missing")}  ·  Deno={(tools.DenoInstalled ? "OK" : "Missing")}  ·  FFmpeg={(tools.FfmpegInstalled ? "OK" : "Missing")}";
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
        => await RunUpdateCheckAsync();

    private async Task RunUpdateCheckAsync()
    {
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        var cts = new CancellationTokenSource();
        _updateCts = cts;

        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.Visibility = Visibility.Collapsed;
        CancelUpdateBtn.Visibility = Visibility.Collapsed;
        UpdateProgressBar.Visibility = Visibility.Collapsed;
        UpdateProgressBar.Value = 0;
        UpdateStatusText.Text = "Checking GitHub Releases...";

        try
        {
            var updater = new SelfUpdater();
            var res = await updater.CheckForUpdatesAsync(_manager.Settings, cts.Token);
            if (cts.IsCancellationRequested) return;
            DisplayUpdateResult(res);
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText.Text = "Update check cancelled.";
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Could not check updates: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_updateCts, cts))
            {
                _updateCts = null;
                CheckUpdateBtn.IsEnabled = true;
            }
            cts.Dispose();
        }
    }

    private void DisplayUpdateResult(UpdateCheckResult res)
    {
        _latestResult = res;

        ViewReleaseBtn.Visibility = !string.IsNullOrWhiteSpace(res.ReleasePageUrl)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (res.UpdateAvailable)
        {
            var sizeText = res.InstallerSizeBytes > 0
                ? $" ({FormatUtils.FormatBytes(res.InstallerSizeBytes)})"
                : string.Empty;
            UpdateStatusText.Text = $"New version available: v{res.LatestVersion}{sizeText}";
            InstallUpdateBtn.Visibility = Visibility.Visible;
            InstallUpdateBtn.IsEnabled = !string.IsNullOrWhiteSpace(res.InstallerUrl);
        }
        else
        {
            UpdateStatusText.Text = res.ReleaseNotes == "No published releases found on GitHub yet."
                ? "No published releases found on GitHub yet."
                : $"You are running the latest version (v{SelfUpdater.CurrentVersion}) ✓";
            InstallUpdateBtn.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(res.ReleaseNotes))
        {
            ReleaseNotesBox.Text = res.ReleaseNotes.Trim();
            ReleaseNotesBox.Visibility = Visibility.Visible;
        }
        else
        {
            ReleaseNotesBox.Visibility = Visibility.Collapsed;
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_latestResult is null || string.IsNullOrWhiteSpace(_latestResult.InstallerUrl))
            return;

        _updateCts?.Cancel();
        _updateCts?.Dispose();
        var cts = new CancellationTokenSource();
        _updateCts = cts;

        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        CancelUpdateBtn.Visibility = Visibility.Visible;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.Value = 0;

        var targetVersion = _latestResult.LatestVersion;
        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            UpdateProgressBar.Value = p.Percent;
            if (p.Stage == "Downloading")
            {
                var totalLabel = p.TotalBytes > 0 ? FormatUtils.FormatBytes(p.TotalBytes) : "…";
                UpdateStatusText.Text = $"Downloading v{targetVersion}... {FormatUtils.FormatBytes(p.BytesReceived)} / {totalLabel} ({p.Percent:0}%)";
            }
            else
            {
                UpdateStatusText.Text = p.Stage;
            }
        });

        try
        {
            var updater = new SelfUpdater();
            var installerPath = await updater.DownloadAndVerifyInstallerAsync(_latestResult, _manager.Settings, progress, cts.Token);

            UpdateStatusText.Text = "Installer launched — closing Luka Downloader to apply update...";
            UpdateProgressBar.Value = 100;
            SelfUpdater.LaunchInstaller(installerPath);

            if (_onBeforeInstallExit is not null)
            {
                _onBeforeInstallExit();
            }
            else
            {
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText.Text = "Update download cancelled.";
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            InstallUpdateBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Update failed: {ex.Message}";
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            InstallUpdateBtn.IsEnabled = true;
        }
        finally
        {
            if (ReferenceEquals(_updateCts, cts))
            {
                _updateCts = null;
                CheckUpdateBtn.IsEnabled = true;
                CancelUpdateBtn.Visibility = Visibility.Collapsed;
            }
            cts.Dispose();
        }
    }

    private void CancelUpdate_Click(object sender, RoutedEventArgs e)
    {
        _updateCts?.Cancel();
    }

    private void ViewRelease_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_latestResult?.ReleasePageUrl))
            WindowsIntegrationService.OpenUrl(_latestResult.ReleasePageUrl);
    }

    private void GitHub_Click(object sender, RoutedEventArgs e)
    {
        WindowsIntegrationService.OpenUrl(RepoUrl);
    }

    private void CopyInfo_Click(object sender, RoutedEventArgs e)
    {
        var report =
            $"Luka Downloader v{SelfUpdater.CurrentVersion}\n" +
            $"{BuildEnvironmentSummary()}\n" +
            $"Repository: {RepoUrl}";
        System.Windows.Clipboard.SetText(report);
        CopyInfoBtn.Content = "Copied ✓";
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
