using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

internal sealed class TorrentSelectableFileRow : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public int Index { get; init; }
    public int DisplayIndex => Index + 1;
    public string Path { get; init; } = string.Empty;
    public long LengthBytes { get; init; }
    public string SizeText { get; init; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class AddDownloadDialog : Window
{
    private readonly DownloadManager _manager;
    private MediaInfo? _probedMedia;
    private TorrentProbeResult? _probedTorrent;
    private string? _probedTarget;
    private readonly List<TorrentSelectableFileRow> _allTorrentFiles = [];
    private CancellationTokenSource? _torrentProbeCts;
    private DispatcherTimer? _torrentDebounceTimer;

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

        _torrentDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _torrentDebounceTimer.Tick += async (_, _) =>
        {
            _torrentDebounceTimer.Stop();
            var target = TorrentBox.Text.Trim();
            if (ShouldAutoProbeTorrent(target) && !string.Equals(target, _probedTarget, StringComparison.Ordinal))
                await LoadTorrentFilesAsync();
        };

        Loaded += async (_, _) =>
        {
            if (ModeTabs.SelectedIndex == 2 && !string.IsNullOrWhiteSpace(TorrentBox.Text))
                await LoadTorrentFilesAsync();
        };

        Closed += (_, _) =>
        {
            _torrentDebounceTimer?.Stop();
            _torrentProbeCts?.Cancel();
            _torrentProbeCts?.Dispose();
            _torrentProbeCts = null;
        };
    }

    private static bool ShouldAutoProbeTorrent(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        if (target.StartsWith("magnet:?xt=", StringComparison.OrdinalIgnoreCase)) return true;
        if (target.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) &&
            (File.Exists(target) || target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var picked = WindowsIntegrationService.PickFolder(SaveDirBox.Text, "Select download folder");
        if (!string.IsNullOrWhiteSpace(picked))
            SaveDirBox.Text = picked;
    }

    private void TorrentBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _torrentDebounceTimer?.Stop();
        var target = TorrentBox.Text.Trim();
        if (ShouldAutoProbeTorrent(target) && !string.Equals(target, _probedTarget, StringComparison.Ordinal))
            _torrentDebounceTimer?.Start();
    }

    private async void BrowseTorrent_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Torrent Files (*.torrent)|*.torrent|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            _torrentDebounceTimer?.Stop();
            TorrentBox.Text = dlg.FileName;
            await LoadTorrentFilesAsync();
        }
    }

    private async void LoadTorrentBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_torrentProbeCts is not null)
        {
            _torrentProbeCts.Cancel();
            return;
        }
        await LoadTorrentFilesAsync();
    }

    private async Task LoadTorrentFilesAsync()
    {
        var target = TorrentBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            TorrentStatusText.Text = "Please enter a magnet link or select a .torrent file first.";
            return;
        }

        _torrentDebounceTimer?.Stop();
        _torrentProbeCts?.Cancel();
        _torrentProbeCts?.Dispose();

        var isMagnet = target.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        var cts = new CancellationTokenSource(isMagnet ? TimeSpan.FromSeconds(60) : TimeSpan.FromSeconds(30));
        _torrentProbeCts = cts;
        LoadTorrentBtn.Content = "Cancel Fetch";
        TorrentStatusText.Text = isMagnet
            ? "Fetching magnet metadata from peers / DHT (may take 5–30s)... You can also click Start Download immediately."
            : "Reading .torrent file...";

        try
        {
            var result = await _manager.ProbeTorrentAsync(target, cts.Token);
            if (cts.IsCancellationRequested) return;

            _probedTorrent = result;
            _probedTarget = target;
            _allTorrentFiles.Clear();
            foreach (var f in result.Files)
            {
                _allTorrentFiles.Add(new TorrentSelectableFileRow
                {
                    Index = f.Index,
                    Path = f.Path,
                    LengthBytes = f.LengthBytes,
                    SizeText = FormatUtils.FormatBytes(f.LengthBytes),
                    IsSelected = true
                });
            }

            TorrentNameText.Text = $"{result.Name}  ·  {result.Files.Count} file(s)  ·  {FormatUtils.FormatBytes(result.TotalBytes)}";
            ApplyTorrentFileFilter();
            UpdateTorrentSelectionSummary();
            TorrentStatusText.Text = $"Loaded {result.Files.Count} file(s). Uncheck any files you want to skip.";
        }
        catch (OperationCanceledException)
        {
            TorrentStatusText.Text = "Metadata fetch cancelled. You can still start the torrent or click Load Files again.";
        }
        catch (Exception ex)
        {
            TorrentStatusText.Text = $"Could not load torrent files: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_torrentProbeCts, cts))
            {
                _torrentProbeCts = null;
                LoadTorrentBtn.Content = "Load Files";
            }
            cts.Dispose();
        }
    }

    private List<TorrentSelectableFileRow> GetFilteredTorrentRows()
    {
        var query = TorrentFileFilterBox?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
            return _allTorrentFiles.ToList();
        return _allTorrentFiles.Where(f => f.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void ApplyTorrentFileFilter()
    {
        TorrentFilesGrid.ItemsSource = GetFilteredTorrentRows();
    }

    private void UpdateTorrentSelectionSummary()
    {
        var totalCount = _allTorrentFiles.Count;
        if (totalCount == 0)
        {
            TorrentSelectedSummaryText.Text = string.Empty;
            return;
        }
        var selCount = _allTorrentFiles.Count(f => f.IsSelected);
        var totalBytes = _allTorrentFiles.Sum(f => f.LengthBytes);
        var selBytes = _allTorrentFiles.Where(f => f.IsSelected).Sum(f => f.LengthBytes);
        TorrentSelectedSummaryText.Text = $"Selected: {selCount} / {totalCount} files ({FormatUtils.FormatBytes(selBytes)} / {FormatUtils.FormatBytes(totalBytes)})";
    }

    private void TorrentFileFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyTorrentFileFilter();
    }

    private void TorrentSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetFilteredTorrentRows()) row.IsSelected = true;
        UpdateTorrentSelectionSummary();
    }

    private void TorrentSelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetFilteredTorrentRows()) row.IsSelected = false;
        UpdateTorrentSelectionSummary();
    }

    private void TorrentInvertSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetFilteredTorrentRows()) row.IsSelected = !row.IsSelected;
        UpdateTorrentSelectionSummary();
    }

    private void TorrentFileCheck_Click(object sender, RoutedEventArgs e)
        => UpdateTorrentSelectionSummary();

    private void TorrentFilesGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        var selected = TorrentFilesGrid.SelectedItems.OfType<TorrentSelectableFileRow>().ToList();
        if (selected.Count == 0) return;

        var targetState = selected.Any(r => !r.IsSelected);
        foreach (var row in selected) row.IsSelected = targetState;
        UpdateTorrentSelectionSummary();
        e.Handled = true;
    }

    private void TorrentFilesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TorrentFilesGrid.SelectedItem is not TorrentSelectableFileRow row) return;
        row.IsSelected = !row.IsSelected;
        UpdateTorrentSelectionSummary();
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

                var protocol = DownloadManager.DetectProtocol(url);
                if (protocol == DownloadProtocol.Torrent)
                {
                    ModeTabs.SelectedIndex = 2;
                    TorrentBox.Text = url;
                    _ = LoadTorrentFilesAsync();
                    TorrentStatusText.Text = "Switched to Torrent tab — choose the files you want to download, then click Start Download.";
                    return;
                }

                CreatedItems.Add(new DownloadItem
                {
                    Url = url,
                    FileName = string.IsNullOrWhiteSpace(FileNameBox.Text) ? string.Empty : FilenameResolver.Sanitize(FileNameBox.Text),
                    SaveDirectory = saveDir,
                    QueueName = queue,
                    ConnectionCount = conns,
                    Protocol = protocol,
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
                _torrentDebounceTimer?.Stop();
                _torrentProbeCts?.Cancel();

                var target = TorrentBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(target))
                {
                    System.Windows.MessageBox.Show(this, "Enter a magnet link or select a .torrent file.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (_probedTorrent is not null && _allTorrentFiles.Count > 0 && string.Equals(_probedTarget, target, StringComparison.Ordinal))
                {
                    var selectedIndices = _allTorrentFiles.Where(f => f.IsSelected).Select(f => f.Index).ToList();
                    if (selectedIndices.Count == 0)
                    {
                        System.Windows.MessageBox.Show(this, "Please select at least one file to download.", "Luka Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    var isPartial = selectedIndices.Count < _allTorrentFiles.Count;
                    var selectedBytes = _allTorrentFiles.Where(f => f.IsSelected).Sum(f => f.LengthBytes);

                    CreatedItems.Add(new DownloadItem
                    {
                        Url = target,
                        FileName = _probedTorrent.Name,
                        TotalBytes = selectedBytes,
                        TorrentSelectedFiles = isPartial ? selectedIndices : null,
                        SaveDirectory = saveDir,
                        QueueName = queue,
                        Category = "Torrents",
                        Protocol = DownloadProtocol.Torrent,
                        ConnectionCount = 1
                    });
                }
                else
                {
                    CreatedItems.Add(new DownloadItem
                    {
                        Url = target,
                        SaveDirectory = saveDir,
                        QueueName = queue,
                        Category = "Torrents",
                        Protocol = DownloadProtocol.Torrent,
                        ConnectionCount = 1
                    });
                }
                break;
            }
        }

        StartImmediately = startNow;
        DialogResult = true;
    }
}
