using System.Windows;
using System.Windows.Controls;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

public partial class AddDownloadDialog : Window
{
    private readonly DownloadManager _manager;
    private MediaInfo? _probedMedia;

    public List<DownloadItem> CreatedItems { get; } = [];
    public bool StartImmediately { get; private set; }

    public AddDownloadDialog(
        DownloadManager manager,
        string? initialUrl = null,
        int initialTab = 0,
        string? referer = null,
        string? cookies = null,
        string? userAgent = null)
    {
        InitializeComponent();
        _manager = manager;

        SaveDirBox.Text = manager.Settings.DefaultDownloadFolder;
        ConnectionsBox.Text = manager.Settings.MaxConnectionsPerDownload.ToString();
        QueueCombo.ItemsSource = manager.Settings.Queues.Select(q => q.Name).ToList();
        QueueCombo.SelectedIndex = 0;

        ModeTabs.SelectedIndex = Math.Clamp(initialTab, 0, 2);

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            if (initialUrl.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) || initialUrl.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                ModeTabs.SelectedIndex = 2;
                TorrentBox.Text = initialUrl;
            }
            else if (initialTab == 1)
            {
                VideoUrlBox.Text = initialUrl;
            }
            else
            {
                UrlBox.Text = initialUrl;
                VideoUrlBox.Text = initialUrl;
            }
        }

        if (!string.IsNullOrWhiteSpace(referer)) RefererBox.Text = referer;
        if (!string.IsNullOrWhiteSpace(cookies)) CookiesBox.Text = cookies;
        if (!string.IsNullOrWhiteSpace(userAgent)) UserAgentBox.Text = userAgent;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var picked = WindowsIntegrationService.PickFolder(SaveDirBox.Text, "Select download folder");
        if (!string.IsNullOrWhiteSpace(picked))
            SaveDirBox.Text = picked;
    }

    private void BrowseTorrent_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Torrent Files (*.torrent)|*.torrent|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            TorrentBox.Text = dlg.FileName;
    }

    private async void ProbeBtn_Click(object sender, RoutedEventArgs e)
    {
        var url = VideoUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;

        ProbeBtn.IsEnabled = false;
        VideoStatusText.Text = "Fetching info via yt-dlp (downloads yt-dlp automatically if needed)...";
        try
        {
            _probedMedia = await _manager.YtDlp.ProbeAsync(url, _manager.Settings, CookiesBox.Text.Trim());
            MediaTitleText.Text = _probedMedia.Title;

            if (_probedMedia.IsPlaylist)
            {
                SingleVideoPanel.Visibility = Visibility.Collapsed;
                PlaylistList.Visibility = Visibility.Visible;
                PlaylistList.ItemsSource = _probedMedia.PlaylistEntries;
                VideoStatusText.Text = $"Playlist loaded: {_probedMedia.PlaylistEntries.Count} items.";
            }
            else
            {
                PlaylistList.Visibility = Visibility.Collapsed;
                SingleVideoPanel.Visibility = Visibility.Visible;
                FormatCombo.ItemsSource = _probedMedia.Formats;
                FormatCombo.DisplayMemberPath = nameof(MediaFormatInfo.DisplayLabel);
                if (_probedMedia.Formats.Count > 0) FormatCombo.SelectedIndex = 0;
                VideoStatusText.Text = $"Found {_probedMedia.Formats.Count} format(s).";
            }
        }
        catch (Exception ex)
        {
            VideoStatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            ProbeBtn.IsEnabled = true;
        }
    }

    private void CopyVideoStatusBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(VideoStatusText.Text))
        {
            System.Windows.Clipboard.SetText(VideoStatusText.Text);
            CopyVideoStatusBtn.Content = "Copied ✓";
        }
    }

    private void AddToQueue_Click(object sender, RoutedEventArgs e) => Confirm(startNow: false);
    private void StartNow_Click(object sender, RoutedEventArgs e) => Confirm(startNow: true);
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Confirm(bool startNow)
    {
        CreatedItems.Clear();
        var saveDir = string.IsNullOrWhiteSpace(SaveDirBox.Text) ? _manager.Settings.DefaultDownloadFolder : SaveDirBox.Text.Trim();
        var queue = QueueCombo.SelectedItem?.ToString() ?? "Main Queue";
        var conns = int.TryParse(ConnectionsBox.Text, out var c) ? Math.Clamp(c, 1, 32) : _manager.Settings.MaxConnectionsPerDownload;
        var limitKb = long.TryParse(SpeedLimitBox.Text, out var l) ? Math.Max(0, l) : 0;

        switch (ModeTabs.SelectedIndex)
        {
            case 0: // Direct URL / FTP / HLS
            {
                var url = UrlBox.Text.Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out _))
                {
                    System.Windows.MessageBox.Show(this, "Please enter a valid download URL.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                CreatedItems.Add(new DownloadItem
                {
                    Url = url,
                    FileName = string.IsNullOrWhiteSpace(FileNameBox.Text) ? string.Empty : FilenameResolver.Sanitize(FileNameBox.Text),
                    SaveDirectory = saveDir,
                    QueueName = queue,
                    ConnectionCount = conns,
                    Protocol = DownloadManager.DetectProtocol(url),
                    Username = string.IsNullOrWhiteSpace(UsernameBox.Text) ? null : UsernameBox.Text.Trim(),
                    Password = string.IsNullOrEmpty(PasswordBox.Password) ? null : PasswordBox.Password,
                    Referer = string.IsNullOrWhiteSpace(RefererBox.Text) ? null : RefererBox.Text.Trim(),
                    Cookies = string.IsNullOrWhiteSpace(CookiesBox.Text) ? null : CookiesBox.Text.Trim(),
                    UserAgent = string.IsNullOrWhiteSpace(UserAgentBox.Text) ? null : UserAgentBox.Text.Trim(),
                    ChecksumAlgorithm = (ChecksumAlgBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "SHA256",
                    ExpectedChecksum = string.IsNullOrWhiteSpace(ChecksumBox.Text) ? null : ChecksumBox.Text.Trim(),
                    PerDownloadSpeedLimitBytes = limitKb * 1024
                });
                break;
            }
            case 1: // Video / Audio / Playlist
            {
                var url = VideoUrlBox.Text.Trim();
                if (_probedMedia is { IsPlaylist: true })
                {
                    var selected = _probedMedia.PlaylistEntries.Where(x => x.IsSelected).ToList();
                    if (selected.Count == 0)
                    {
                        System.Windows.MessageBox.Show(this, "Select at least one playlist item.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    foreach (var entry in selected)
                    {
                        CreatedItems.Add(new DownloadItem
                        {
                            Url = entry.Url,
                            SaveDirectory = saveDir,
                            QueueName = queue,
                            Category = "Videos",
                            Protocol = DownloadProtocol.Video,
                            ConnectionCount = 1,
                            AudioOnly = AudioOnlyCheck.IsChecked == true,
                            AudioFormat = (AudioFormatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "mp3",
                            EmbedSubtitles = EmbedSubsCheck.IsChecked == true,
                            SubtitleLangs = _probedMedia.SubtitleLanguages.Count > 0 ? "en.*" : null,
                            EmbedThumbnail = EmbedThumbCheck.IsChecked == true
                        });
                    }
                }
                else
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out _))
                    {
                        System.Windows.MessageBox.Show(this, "Please enter a valid video URL.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    var fmt = FormatCombo.SelectedItem as MediaFormatInfo;
                    CreatedItems.Add(new DownloadItem
                    {
                        Url = url,
                        SaveDirectory = saveDir,
                        QueueName = queue,
                        Category = AudioOnlyCheck.IsChecked == true ? "Music" : "Videos",
                        Protocol = DownloadProtocol.Video,
                        ConnectionCount = 1,
                        VideoFormatId = fmt?.FormatId,
                        AudioOnly = AudioOnlyCheck.IsChecked == true,
                        AudioFormat = (AudioFormatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "mp3",
                        ClipStart = string.IsNullOrWhiteSpace(ClipStartBox.Text) ? null : ClipStartBox.Text.Trim(),
                        ClipEnd = string.IsNullOrWhiteSpace(ClipEndBox.Text) ? null : ClipEndBox.Text.Trim(),
                        EmbedSubtitles = EmbedSubsCheck.IsChecked == true,
                        SubtitleLangs = "en.*",
                        EmbedThumbnail = EmbedThumbCheck.IsChecked == true,
                        Cookies = string.IsNullOrWhiteSpace(CookiesBox.Text) ? null : CookiesBox.Text.Trim()
                    });
                }
                break;
            }
            case 2: // Torrent / Magnet
            {
                var target = TorrentBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(target))
                {
                    System.Windows.MessageBox.Show(this, "Enter a magnet link or select a .torrent file.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                CreatedItems.Add(new DownloadItem
                {
                    Url = target,
                    SaveDirectory = saveDir,
                    QueueName = queue,
                    Category = "Torrents",
                    Protocol = DownloadProtocol.Torrent,
                    ConnectionCount = 1
                });
                break;
            }
        }

        StartImmediately = startNow;
        DialogResult = true;
    }
}
