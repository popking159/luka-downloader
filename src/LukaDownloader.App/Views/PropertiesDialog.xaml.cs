using System.IO;
using System.Windows;
using System.Windows.Controls;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

public partial class PropertiesDialog : Window
{
    private readonly DownloadManager _manager;
    private readonly DownloadItem _item;

    public PropertiesDialog(DownloadManager manager, DownloadItem item, bool openChecksumTab = false)
    {
        InitializeComponent();
        _manager = manager;
        _item = item;

        FileNameText.Text = string.IsNullOrWhiteSpace(item.FileName) ? "(auto)" : item.FileName;
        SavePathText.Text = item.FullPath;
        UrlBox.Text = item.Url;
        RefererBox.Text = item.Referer ?? string.Empty;
        SpeedLimitBox.Text = (item.PerDownloadSpeedLimitBytes / 1024).ToString();
        ExpectedBox.Text = item.ExpectedChecksum ?? string.Empty;
        ComputedBox.Text = item.ComputedChecksum ?? string.Empty;

        StatsText.Text = MainWindow.FormatDiagnostics(manager, item);

        if (openChecksumTab)
        {
            var tc = (System.Windows.Controls.TabControl)((Grid)Content).Children[0];
            tc.SelectedIndex = 1;
        }
    }

    private void CopyStatusBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(StatsText.Text))
        {
            System.Windows.Clipboard.SetText(StatsText.Text);
            CopyStatusBtn.Content = "Copied ✓";
        }
    }

    private async void VerifyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_item.FullPath))
        {
            VerifyResultText.Text = "File does not exist on disk yet.";
            return;
        }

        VerifyBtn.IsEnabled = false;
        var alg = (AlgCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "SHA256";
        var progress = new Progress<double>(p => HashProgress.Value = p);
        try
        {
            var res = await ChecksumService.VerifyAsync(_item.FullPath, alg, ExpectedBox.Text, progress);
            ComputedBox.Text = res.ComputedHash;
            _item.ComputedChecksum = res.ComputedHash;
            _item.ChecksumAlgorithm = alg;
            _item.ExpectedChecksum = res.ExpectedHash;

            if (res.IsMatch == true)
            {
                VerifyResultText.Foreground = TryFindResource("SuccessBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LimeGreen;
                VerifyResultText.Text = $"MATCH ({res.Algorithm} verified OK)";
            }
            else if (res.IsMatch == false)
            {
                VerifyResultText.Foreground = TryFindResource("DangerBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.OrangeRed;
                VerifyResultText.Text = $"MISMATCH ({res.Algorithm} does not match expected hash)";
            }
            else
            {
                VerifyResultText.Foreground = TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DeepSkyBlue;
                VerifyResultText.Text = $"{res.Algorithm} computed.";
            }
        }
        catch (Exception ex)
        {
            VerifyResultText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            VerifyBtn.IsEnabled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var newUrl = UrlBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(newUrl) && !string.Equals(newUrl, _item.Url, StringComparison.Ordinal))
        {
            _manager.RefreshLink(_item.Id, newUrl, RefererBox.Text.Trim());
        }
        else
        {
            _item.Referer = string.IsNullOrWhiteSpace(RefererBox.Text) ? null : RefererBox.Text.Trim();
        }

        if (long.TryParse(SpeedLimitBox.Text, out var kb))
            _item.PerDownloadSpeedLimitBytes = Math.Max(0, kb) * 1024;

        DialogResult = true;
    }
}
