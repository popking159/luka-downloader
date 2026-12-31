using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

public sealed record TorrentPickerItem(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed class TorrentFileRow : INotifyPropertyChanged
{
    private string _sizeText = string.Empty;
    private string _progressText = string.Empty;
    private string _priority = string.Empty;

    public int Index { get; init; }
    public string Path { get; init; } = string.Empty;

    public string SizeText
    {
        get => _sizeText;
        set
        {
            if (_sizeText == value) return;
            _sizeText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        }
    }

    public string ProgressText
    {
        get => _progressText;
        set
        {
            if (_progressText == value) return;
            _progressText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProgressText)));
        }
    }

    public string Priority
    {
        get => _priority;
        set
        {
            if (_priority == value) return;
            _priority = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Priority)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public bool IsSelected => !Priority.Equals("DoNotDownload", StringComparison.OrdinalIgnoreCase);

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class TorrentPeerRow
{
    public string Endpoint { get; init; } = string.Empty;
    public string Client { get; init; } = string.Empty;
    public string ProgressText { get; init; } = string.Empty;
    public string DlSpeedText { get; init; } = string.Empty;
    public string UlSpeedText { get; init; } = string.Empty;
    public string Direction { get; init; } = string.Empty;
    public string Flags { get; init; } = string.Empty;
}

public partial class TorrentInfoWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly DispatcherTimer _refreshTimer;
    private readonly ObservableCollection<TorrentFileRow> _fileRows = [];
    private string? _selectedId;
    private string? _fileRowsTorrentId;
    private string _currentMagnet = string.Empty;
    private string _currentSavePath = string.Empty;
    private bool _refreshing;
    private bool _loadedLimitsForId;

    public TorrentInfoWindow(DownloadManager manager, string? initialTorrentId = null)
    {
        InitializeComponent();
        _manager = manager;
        _selectedId = initialTorrentId;
        FilesGrid.ItemsSource = _fileRows;

        ReloadTorrentSelector(initialTorrentId);

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refreshTimer.Tick += async (_, _) => await RefreshLiveSnapshotAsync();
        _refreshTimer.Start();
        Closed += (_, _) => _refreshTimer.Stop();

        Loaded += async (_, _) => await RefreshLiveSnapshotAsync();
    }

    private void ReloadTorrentSelector(string? selectId = null)
    {
        var torrents = _manager.GetAllItems()
            .Where(x => x.Protocol == DownloadProtocol.Torrent)
            .Select(x => new TorrentPickerItem(x.Id, string.IsNullOrWhiteSpace(x.FileName) ? x.Url : x.FileName))
            .ToList();

        TorrentSelector.ItemsSource = torrents;
        if (torrents.Count == 0)
        {
            _selectedId = null;
            FooterStatusText.Text = "No torrents yet. Click '+ .torrent' or '+ Magnet' to add one.";
            return;
        }

        var target = selectId is not null ? torrents.FirstOrDefault(t => t.Id == selectId) : null;
        TorrentSelector.SelectedItem = target ?? torrents[0];
        _selectedId = (TorrentSelector.SelectedItem as TorrentPickerItem)?.Id;
    }

    private void TorrentSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedId = (TorrentSelector.SelectedItem as TorrentPickerItem)?.Id;
        _loadedLimitsForId = false;
        _ = RefreshLiveSnapshotAsync();
    }

    private async Task RefreshLiveSnapshotAsync()
    {
        if (_refreshing || string.IsNullOrWhiteSpace(_selectedId)) return;
        _refreshing = true;
        try
        {
            var snap = await _manager.GetTorrentSnapshotAsync(_selectedId);
            if (snap is null) return;

            StateValue.Text = snap.State;
            ProgressValue.Text = $"{snap.ProgressPercent:0.0}%";
            DlSpeedValue.Text = FormatUtils.FormatSpeed(snap.DownloadSpeedBytesPerSec);
            UlSpeedValue.Text = FormatUtils.FormatSpeed(snap.UploadSpeedBytesPerSec);
            TransferValue.Text = $"{FormatUtils.FormatBytes(snap.DownloadedBytes)} / {FormatUtils.FormatBytes(snap.TotalBytes)}";
            RatioValue.Text = $"{FormatUtils.FormatBytes(snap.UploadedBytes)} ({snap.ShareRatio:0.00})";
            PeersValue.Text = $"{snap.ConnectedSeeds} / {snap.ConnectedLeechers} / {snap.OpenConnections}";
            EtaDhtValue.Text = $"{FormatUtils.FormatEta(snap.EtaSeconds)} / {snap.DhtNodes}";

            InfoHashBox.Text = string.IsNullOrWhiteSpace(snap.InfoHashV1) ? (string.IsNullOrWhiteSpace(snap.InfoHashV2) ? "— (waiting for metadata)" : snap.InfoHashV2) : snap.InfoHashV1;
            SavePathBox.Text = snap.SavePath;
            _currentMagnet = snap.MagnetUri;
            _currentSavePath = snap.SavePath;

            var metaParts = new List<string>();
            if (snap.HashFails > 0) metaParts.Add($"Hash fails: {snap.HashFails}");
            if (!string.IsNullOrWhiteSpace(snap.Comment)) metaParts.Add($"Comment: {snap.Comment}");
            if (!string.IsNullOrWhiteSpace(snap.CreatedBy)) metaParts.Add($"Created by: {snap.CreatedBy}");
            if (!string.IsNullOrWhiteSpace(snap.ErrorMessage)) metaParts.Add($"Note/Error: {snap.ErrorMessage}");
            MetaExtraText.Text = metaParts.Count > 0 ? string.Join("   |   ", metaParts) : (snap.IsActiveEngineLoaded ? "Live engine connected." : "Torrent is currently paused/stopped. Click Start / Resume to inspect live peers, trackers & piece map.");

            if (!_loadedLimitsForId)
            {
                DlLimitBox.Text = (snap.MaxDownloadLimitBytes / 1024).ToString();
                UlLimitBox.Text = (snap.MaxUploadLimitBytes / 1024).ToString();
                SeedCheck.IsChecked = snap.SeedAfterComplete;
                _loadedLimitsForId = true;
            }

            // Render Piece Map
            PiecesInfoText.Text = snap.PieceCount > 0
                ? $"{snap.CompletedPieces} / {snap.PieceCount} pieces ({FormatUtils.FormatBytes(snap.PieceLength)} each)"
                : "No piece map yet";
            RenderPieceMap(snap.PieceMapSample, snap.ProgressPercent);

            // Files (update in place so row selection & scroll position don't jump)
            var needsRebuild = _fileRowsTorrentId != _selectedId || _fileRows.Count != snap.Files.Count;
            if (!needsRebuild)
            {
                for (var i = 0; i < snap.Files.Count; i++)
                {
                    if (_fileRows[i].Index != snap.Files[i].Index || _fileRows[i].Path != snap.Files[i].Path)
                    {
                        needsRebuild = true;
                        break;
                    }
                }
            }

            if (needsRebuild)
            {
                _fileRows.Clear();
                foreach (var f in snap.Files)
                {
                    _fileRows.Add(new TorrentFileRow
                    {
                        Index = f.Index,
                        Path = f.Path,
                        SizeText = FormatUtils.FormatBytes(f.LengthBytes),
                        ProgressText = $"{f.ProgressPercent:0.0}%",
                        Priority = f.Priority
                    });
                }
                _fileRowsTorrentId = _selectedId;
            }
            else
            {
                for (var i = 0; i < snap.Files.Count; i++)
                {
                    var f = snap.Files[i];
                    var row = _fileRows[i];
                    row.SizeText = FormatUtils.FormatBytes(f.LengthBytes);
                    row.ProgressText = $"{f.ProgressPercent:0.0}%";
                    row.Priority = f.Priority;
                }
            }

            // Peers
            PeersGrid.ItemsSource = snap.Peers.Select(p => new TorrentPeerRow
            {
                Endpoint = p.Endpoint,
                Client = p.Client,
                ProgressText = $"{p.ProgressPercent:0.0}%",
                DlSpeedText = FormatUtils.FormatSpeed(p.DownloadSpeedBytesPerSec),
                UlSpeedText = FormatUtils.FormatSpeed(p.UploadSpeedBytesPerSec),
                Direction = p.Direction,
                Flags = p.Flags
            }).ToList();

            // Trackers
            TrackersGrid.ItemsSource = snap.Trackers;

            FooterStatusText.Text = snap.IsActiveEngineLoaded
                ? (snap.State is "Hashing" or "HashingPaused"
                    ? $"Verifying existing data (Hashing)... · {snap.Files.Count} file(s)"
                    : snap.State == "Metadata"
                        ? "Fetching torrent metadata from peers / DHT..."
                        : $"Live · {snap.Files.Count} file(s) · {snap.Peers.Count} peer(s) · {snap.Trackers.Count} tracker(s)")
                : "Offline snapshot · Start torrent for live peers, trackers & piece map.";
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Refresh note: {ex.Message}";
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RenderPieceMap(bool[] sample, double fallbackPercent)
    {
        PieceMapGrid.Children.Clear();
        PieceMapGrid.ColumnDefinitions.Clear();

        var doneBrush = TryFindResource("SuccessBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LimeGreen;
        var missingBrush = TryFindResource("BgSurface") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.SlateGray;
        var accentBrush = TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DeepSkyBlue;

        if (sample is { Length: > 0 })
        {
            for (var i = 0; i < sample.Length; i++)
            {
                PieceMapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var cell = new Border
                {
                    Margin = new Thickness(0.5, 0, 0.5, 0),
                    CornerRadius = new CornerRadius(1),
                    Background = sample[i] ? doneBrush : missingBrush
                };
                Grid.SetColumn(cell, i);
                PieceMapGrid.Children.Add(cell);
            }
        }
        else
        {
            var bar = new System.Windows.Controls.ProgressBar { Minimum = 0, Maximum = 100, Value = Math.Clamp(fallbackPercent, 0, 100), Height = 20, Foreground = accentBrush };
            PieceMapGrid.Children.Add(bar);
        }
    }

    private void AddTorrentFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Torrent Files (*.torrent)|*.torrent|All Files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        var addDlg = new AddDownloadDialog(_manager, initialUrl: dlg.FileName, initialTab: 2) { Owner = this };
        if (addDlg.ShowDialog() == true && addDlg.CreatedItems.Count > 0)
        {
            DownloadItem? added = null;
            foreach (var it in addDlg.CreatedItems)
                added = _manager.AddDownload(it, startNow: addDlg.StartImmediately);
            if (added is not null) ReloadTorrentSelector(added.Id);
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void AddMagnet_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddDownloadDialog(_manager, initialTab: 2) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.CreatedItems.Count > 0)
        {
            DownloadItem? added = null;
            foreach (var it in dlg.CreatedItems)
                added = _manager.AddDownload(it, startNow: dlg.StartImmediately);
            if (added is not null) ReloadTorrentSelector(added.Id);
        }
    }

    private void StartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedId)) _manager.StartOrResume(_selectedId);
    }

    private void PauseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedId)) _manager.Pause(_selectedId);
    }

    private void StopBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedId)) _manager.Stop(_selectedId);
    }

    private async void RecheckBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        try
        {
            await _manager.ForceTorrentRecheckAsync(_selectedId);
            FooterStatusText.Text = "Hash recheck started.";
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Recheck error: {ex.Message}";
        }
    }

    private async void AnnounceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        try
        {
            await _manager.ForceTorrentAnnounceAsync(_selectedId);
            FooterStatusText.Text = "Forced tracker + DHT + LPD announce sent.";
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Announce error: {ex.Message}";
        }
    }

    private void CopyMagnetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentMagnet))
        {
            System.Windows.Clipboard.SetText(_currentMagnet);
            CopyMagnetBtn.Content = "Copied ✓";
        }
        else
        {
            FooterStatusText.Text = "No magnet URI available yet (start torrent to load metadata).";
        }
    }

    private void CopyHashBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(InfoHashBox.Text) && !InfoHashBox.Text.StartsWith("—"))
        {
            System.Windows.Clipboard.SetText(InfoHashBox.Text);
            CopyHashBtn.Content = "Copied ✓";
        }
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentSavePath))
            WindowsIntegrationService.OpenFolder(_currentSavePath);
    }

    private async void ApplyLimitsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        var dlKb = long.TryParse(DlLimitBox.Text, out var d) ? Math.Max(0, d) : 0;
        var ulKb = long.TryParse(UlLimitBox.Text, out var u) ? Math.Max(0, u) : 0;
        await _manager.UpdateTorrentLimitsAsync(_selectedId, dlKb * 1024, ulKb * 1024);
        FooterStatusText.Text = $"Applied limits: DL {(dlKb == 0 ? "Unlimited" : $"{dlKb} KB/s")}, UL {(ulKb == 0 ? "Unlimited" : $"{ulKb} KB/s")}.";
    }

    private void SeedCheck_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        var item = _manager.GetItem(_selectedId);
        if (item is not null)
        {
            item.TorrentSeedAfterComplete = SeedCheck.IsChecked == true;
            FooterStatusText.Text = item.TorrentSeedAfterComplete
                ? "Will keep seeding after download completes."
                : "Will stop automatically once download finishes.";
        }
    }

    private async Task SetSelectedFilesPriorityAsync(string priority)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        var selected = FilesGrid.SelectedItems.OfType<TorrentFileRow>().ToList();
        if (selected.Count == 0) return;

        foreach (var f in selected)
            await _manager.SetTorrentFilePriorityAsync(_selectedId, f.Index, priority);

        FooterStatusText.Text = $"Updated {selected.Count} file(s) to {priority}.";
        await RefreshLiveSnapshotAsync();
    }

    private async void PriorityNormal_Click(object sender, RoutedEventArgs e) => await SetSelectedFilesPriorityAsync("Normal");
    private async void PriorityHigh_Click(object sender, RoutedEventArgs e) => await SetSelectedFilesPriorityAsync("High");
    private async void PriorityImmediate_Click(object sender, RoutedEventArgs e) => await SetSelectedFilesPriorityAsync("Immediate");
    private async void PriorityLow_Click(object sender, RoutedEventArgs e) => await SetSelectedFilesPriorityAsync("Low");
    private async void PrioritySkip_Click(object sender, RoutedEventArgs e) => await SetSelectedFilesPriorityAsync("DoNotDownload");

    private async void FileDownloadCheck_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        if (sender is not System.Windows.Controls.CheckBox cb || cb.DataContext is not TorrentFileRow row) return;

        var targetPriority = cb.IsChecked == true ? "Normal" : "DoNotDownload";
        await _manager.SetTorrentFilePriorityAsync(_selectedId, row.Index, targetPriority);
        row.Priority = targetPriority;
        FooterStatusText.Text = targetPriority == "DoNotDownload"
            ? $"Skipped: {row.Path}"
            : $"Enabled: {row.Path}";
        await RefreshLiveSnapshotAsync();
    }

    private async void DownloadAllFiles_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        foreach (var f in _fileRows)
            await _manager.SetTorrentFilePriorityAsync(_selectedId, f.Index, "Normal");
        FooterStatusText.Text = "All files set to Normal priority.";
        await RefreshLiveSnapshotAsync();
    }

    private async void AddTrackerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedId)) return;
        var url = AddTrackerBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            await _manager.AddTorrentTrackerAsync(_selectedId, url);
            AddTrackerBox.Clear();
            FooterStatusText.Text = "Tracker added and announce triggered.";
            await RefreshLiveSnapshotAsync();
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Add tracker failed: {ex.Message}";
        }
    }
}
