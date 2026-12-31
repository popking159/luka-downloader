using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LukaDownloader.App.Localization;
using LukaDownloader.App.Services;
using LukaDownloader.App.ViewModels;
using LukaDownloader.App.Views;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App;

public partial class MainWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly LocalBridgeServer _bridge;
    private readonly SystemTrayService _tray;
    private readonly ClipboardMonitorService _clipboard;
    private readonly ObservableCollection<DownloadRowViewModel> _visibleRows = [];
    private readonly Dictionary<string, DownloadRowViewModel> _rowMap = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _uiTimer;

    private string _selectedCategoryKey = "All";
    private string? _selectedQueueFilter;
    private bool _exiting;
    private bool _syncingSelectors;

    public MainWindow(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;

        DownloadsGrid.ItemsSource = _visibleRows;

        _bridge = new LocalBridgeServer(_manager, () => _manager.Settings.BridgeToken);
        _bridge.MediaReceived += OnBridgeMediaReceived;
        _bridge.TorrentReceived += OnBridgeTorrentReceived;
        _bridge.GrabReceived += OnBridgeGrabReceived;

        _tray = new SystemTrayService();
        _tray.ShowRequested += () => Dispatcher.Invoke(RestoreFromTray);
        _tray.AddUrlRequested += () => Dispatcher.Invoke(() => { RestoreFromTray(); OpenAddDialog(); });
        _tray.PauseAllRequested += () => Dispatcher.Invoke(() => _manager.PauseAll());
        _tray.ResumeAllRequested += () => Dispatcher.Invoke(() => _manager.ResumeAll());
        _tray.ToggleSpeedLimitRequested += () => Dispatcher.Invoke(ToggleSpeedLimit);
        _tray.ExitRequested += () => Dispatcher.Invoke(ExitApplication);

        _clipboard = new ClipboardMonitorService
        {
            IsEnabled = () => _manager.Settings.MonitorClipboard,
            GetExtensions = () => _manager.Settings.GetAllCapturedExtensions()
        };
        _clipboard.UrlDetected += url => Dispatcher.Invoke(() => OnClipboardUrlDetected(url));

        _manager.DownloadAdded += item => Dispatcher.Invoke(() => OnDownloadAdded(item));
        _manager.DownloadUpdated += item => Dispatcher.BeginInvoke(() => OnDownloadUpdated(item));
        _manager.DownloadRemoved += id => Dispatcher.Invoke(() => OnDownloadRemoved(id));
        _manager.DownloadCompleted += item => Dispatcher.Invoke(() => OnDownloadCompleted(item));
        _manager.PostActionTriggered += action => Dispatcher.Invoke(() => OnPostActionTriggered(action));

        LocalizationService.Instance.PropertyChanged += (_, _) => Dispatcher.Invoke(RefreshLocalizedLabels);

        BuildLanguageMenu();
        BuildThemeMenu();
        InitQuickSelectors();
        PopulateExistingItems();
        RefreshLocalizedLabels();
        RefreshSidebar();
        RefreshSpeedLimitButton();

        Loaded += (_, _) =>
        {
            _clipboard.Attach(this);
            StartBridge();
            if (_manager.Settings.AutoCheckUpdates)
                _ = CheckForUpdatesOnStartupAsync();
        };

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _uiTimer.Tick += (_, _) => RefreshLiveStatsAndSegments();
        _uiTimer.Start();
    }

    private void StartBridge()
    {
        try
        {
            _bridge.Start(_manager.Settings.BridgePort);
            BrowserExtensionService.SyncBridgeConfig(_bridge.Port, _manager.Settings.BridgeToken, _manager.Settings.GetAllCapturedExtensions());
            BridgeStatus.Text = $"{LocalizationService.Instance["StatusBridge"]}: {LocalizationService.Instance["Online"]} (127.0.0.1:{_bridge.Port})";
        }
        catch (Exception ex)
        {
            BridgeStatus.Text = $"{LocalizationService.Instance["StatusBridge"]}: {LocalizationService.Instance["Offline"]} ({ex.Message})";
        }
    }

    private void BuildLanguageMenu()
    {
        LanguageMenu.Items.Clear();
        foreach (var opt in LocalizationService.SupportedLanguages)
        {
            var mi = new System.Windows.Controls.MenuItem
            {
                Header = opt.DisplayName,
                Tag = opt.Code,
                IsCheckable = true,
                IsChecked = opt.Code == _manager.Settings.Language
            };
            mi.Click += async (_, _) => await ApplyLanguageAsync(opt.Code);
            LanguageMenu.Items.Add(mi);
        }
    }

    private void BuildThemeMenu()
    {
        ThemeMenu.Items.Clear();
        var currentTheme = ThemeService.NormalizeThemeId(_manager.Settings.Theme);
        foreach (var opt in ThemeService.AvailableThemes)
        {
            var mi = new System.Windows.Controls.MenuItem
            {
                Header = opt.DisplayName,
                Tag = opt.Id,
                IsCheckable = true,
                IsChecked = opt.Id.Equals(currentTheme, StringComparison.OrdinalIgnoreCase)
            };
            mi.Click += async (_, _) => await ApplyThemeAsync(opt.Id);
            ThemeMenu.Items.Add(mi);
        }
    }

    private void InitQuickSelectors()
    {
        _syncingSelectors = true;
        try
        {
            LangQuickCombo.ItemsSource = LocalizationService.SupportedLanguages;
            LangQuickCombo.SelectedValue = _manager.Settings.Language;

            ThemeQuickCombo.ItemsSource = ThemeService.AvailableThemes;
            ThemeQuickCombo.SelectedValue = ThemeService.NormalizeThemeId(_manager.Settings.Theme);
        }
        finally
        {
            _syncingSelectors = false;
        }
    }

    private async Task ApplyLanguageAsync(string code)
    {
        _manager.Settings.Language = code;
        LocalizationService.Instance.CurrentLanguage = code;
        SyncSelectorStates();
        await _manager.UpdateSettingsAsync(_manager.Settings);
    }

    private async Task ApplyThemeAsync(string themeId)
    {
        var normalized = ThemeService.NormalizeThemeId(themeId);
        _manager.Settings.Theme = normalized;
        ThemeService.Apply(normalized);
        SyncSelectorStates();
        await _manager.UpdateSettingsAsync(_manager.Settings);
    }

    private void SyncSelectorStates()
    {
        _syncingSelectors = true;
        try
        {
            var lang = _manager.Settings.Language;
            var theme = ThemeService.NormalizeThemeId(_manager.Settings.Theme);

            foreach (System.Windows.Controls.MenuItem mi in LanguageMenu.Items)
                mi.IsChecked = Equals(mi.Tag, lang);
            foreach (System.Windows.Controls.MenuItem mi in ThemeMenu.Items)
                mi.IsChecked = Equals(mi.Tag, theme);

            LangQuickCombo.SelectedValue = lang;
            ThemeQuickCombo.SelectedValue = theme;
        }
        finally
        {
            _syncingSelectors = false;
        }
    }

    private async void LangQuickCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelectors) return;
        if (LangQuickCombo.SelectedValue is string code)
            await ApplyLanguageAsync(code);
    }

    private async void ThemeQuickCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelectors) return;
        if (ThemeQuickCombo.SelectedValue is string themeId)
            await ApplyThemeAsync(themeId);
    }

    private void PopulateExistingItems()
    {
        foreach (var item in _manager.GetAllItems())
        {
            _rowMap[item.Id] = new DownloadRowViewModel(item);
        }
        ApplyFilter();
    }

    private void RefreshLocalizedLabels()
    {
        var loc = LocalizationService.Instance;
        ColFileName.Header = loc["ColFileName"];
        ColSize.Header = loc["ColSize"];
        ColStatus.Header = loc["ColStatus"];
        ColProgress.Header = loc["ColProgress"];
        ColSpeed.Header = loc["ColSpeed"];
        ColEta.Header = loc["ColEta"];
        ColConnections.Header = loc["ColConnections"];
        ColCategory.Header = loc["ColCategory"];
        ColQueue.Header = loc["ColQueue"];
        ColDate.Header = loc["ColDate"];

        if (_bridge.IsRunning)
            BridgeStatus.Text = $"{loc["StatusBridge"]}: {loc["Online"]} (127.0.0.1:{_bridge.Port})";

        RefreshSidebar();
        RefreshSpeedLimitButton();
        _tray.RefreshLabels(_manager.Settings.GlobalSpeedLimitEnabled);
        SyncSelectorStates();
        foreach (var vm in _rowMap.Values) vm.Refresh();
    }

    private void RefreshSpeedLimitButton()
    {
        var enabled = _manager.Settings.GlobalSpeedLimitEnabled;
        var loc = LocalizationService.Instance;
        var kb = _manager.Settings.GlobalSpeedLimitBytes / 1024;
        SpeedLimitBtnText.Text = enabled
            ? $"{loc["SpeedLimit"]}: {kb} KB/s"
            : $"{loc["SpeedLimit"]}: {loc["Off"]}";
        _tray.RefreshLabels(enabled);
    }

    private void RefreshSidebar()
    {
        var loc = LocalizationService.Instance;
        var all = _manager.GetAllItems();

        var cats = new List<SidebarItemViewModel>
        {
            new() { Key = "All", Icon = "📥", Label = loc["CatAll"], Count = all.Count },
            new() { Key = "Active", Icon = "⚡", Label = loc["CatActive"], Count = all.Count(x => x.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging) },
            new() { Key = "Completed", Icon = "✓", Label = loc["CatCompleted"], Count = all.Count(x => x.Status == DownloadStatus.Completed) },
            new() { Key = "Paused", Icon = "⏸", Label = loc["CatPaused"], Count = all.Count(x => x.Status is DownloadStatus.Paused or DownloadStatus.Stopped or DownloadStatus.Error) },
            new() { Key = "Queued", Icon = "⏱", Label = loc["CatQueued"], Count = all.Count(x => x.Status == DownloadStatus.Queued) },
            new() { Key = "Videos", Icon = "🎬", Label = loc["CatVideos"], Count = all.Count(x => x.Category == "Videos") },
            new() { Key = "Music", Icon = "🎵", Label = loc["CatMusic"], Count = all.Count(x => x.Category == "Music") },
            new() { Key = "Compressed", Icon = "🗜", Label = loc["CatCompressed"], Count = all.Count(x => x.Category == "Compressed") },
            new() { Key = "Documents", Icon = "📄", Label = loc["CatDocuments"], Count = all.Count(x => x.Category == "Documents") },
            new() { Key = "Programs", Icon = "⚙", Label = loc["CatPrograms"], Count = all.Count(x => x.Category == "Programs") },
            new() { Key = "Images", Icon = "🖼", Label = loc["CatImages"], Count = all.Count(x => x.Category == "Images") },
            new() { Key = "Torrents", Icon = "🧲", Label = loc["CatTorrents"], Count = all.Count(x => x.Category == "Torrents") }
        };

        // Append any user-defined custom categories dynamically
        var builtIn = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Videos", "Music", "Compressed", "Documents", "Programs", "Images", "Torrents"
        };
        foreach (var custom in _manager.Settings.Categories.Where(c => !builtIn.Contains(c.Name)))
        {
            cats.Add(new SidebarItemViewModel
            {
                Key = custom.Name,
                Icon = "📁",
                Label = custom.Name,
                Count = all.Count(x => x.Category.Equals(custom.Name, StringComparison.OrdinalIgnoreCase))
            });
        }

        CategoryList.ItemsSource = cats;

        var queues = _manager.Settings.Queues.Select(q => new SidebarItemViewModel
        {
            Key = q.Name,
            Label = q.Name,
            IsQueue = true,
            Count = all.Count(x => x.QueueName.Equals(q.Name, StringComparison.OrdinalIgnoreCase))
        }).ToList();

        QueueList.ItemsSource = queues;
    }

    private void ApplyFilter()
    {
        var query = SearchBox?.Text?.Trim() ?? string.Empty;
        IEnumerable<DownloadRowViewModel> items = _rowMap.Values;

        if (!string.IsNullOrWhiteSpace(_selectedQueueFilter))
        {
            items = items.Where(r => r.QueueName.Equals(_selectedQueueFilter, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            items = _selectedCategoryKey switch
            {
                "All" => items,
                "Active" => items.Where(r => r.Model.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging),
                "Completed" => items.Where(r => r.Model.Status == DownloadStatus.Completed),
                "Paused" => items.Where(r => r.Model.Status is DownloadStatus.Paused or DownloadStatus.Stopped or DownloadStatus.Error),
                "Queued" => items.Where(r => r.Model.Status == DownloadStatus.Queued),
                _ => items.Where(r => r.Category.Equals(_selectedCategoryKey, StringComparison.OrdinalIgnoreCase))
            };
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(r =>
                r.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Url.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var ordered = items.OrderByDescending(r => r.Model.CreatedAt).ToList();
        _visibleRows.Clear();
        foreach (var vm in ordered) _visibleRows.Add(vm);
    }

    private void RefreshLiveStatsAndSegments()
    {
        var all = _manager.GetAllItems();
        var active = all.Count(x => x.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging);
        var totalSpeed = all.Sum(x => x.SpeedBytesPerSec);
        var loc = LocalizationService.Instance;

        TotalSpeedStatus.Text = $"{loc["StatusTotalSpeed"]}: {FormatUtils.FormatSpeed(totalSpeed)}";
        ActiveCountStatus.Text = $"{loc["StatusActive"]}: {active}";
        TotalCountStatus.Text = $"{all.Count} {loc["Items"]}";

        RenderSegmentsForSelected();
    }

    private void RenderSegmentsForSelected()
    {
        SegmentsCanvasGrid.Children.Clear();
        SegmentsCanvasGrid.ColumnDefinitions.Clear();

        var selected = DownloadsGrid.SelectedItem as DownloadRowViewModel;
        if (selected is null)
        {
            SelectedInfoText.Text = string.Empty;
            return;
        }

        var m = selected.Model;
        SelectedInfoText.Text = $"{m.FileName} · {FormatUtils.FormatBytes(m.DownloadedBytes)} / {FormatUtils.FormatBytes(m.TotalBytes)}";

        var accent = TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DeepSkyBlue;
        var completedBrush = TryFindResource("SuccessBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LimeGreen;
        var trackBrush = TryFindResource("BgSurface") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.SlateGray;

        if (m.Segments.Count > 0)
        {
            var ordered = m.Segments.OrderBy(s => s.Start).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var seg = ordered[i];
                SegmentsCanvasGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, seg.TotalLength), GridUnitType.Star) });
                var cell = new Border
                {
                    Margin = new Thickness(1, 0, 1, 0),
                    Background = trackBrush,
                    CornerRadius = new CornerRadius(2),
                    ClipToBounds = true
                };
                var fill = new Border
                {
                    Background = seg.IsCompleted ? completedBrush : accent,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                    RenderTransformOrigin = new System.Windows.Point(0, 0.5),
                    RenderTransform = new ScaleTransform(Math.Clamp(seg.ProgressPercent / 100.0, 0, 1), 1)
                };
                cell.Child = fill;
                Grid.SetColumn(cell, i);
                SegmentsCanvasGrid.Children.Add(cell);
            }
        }
        else
        {
            SegmentsCanvasGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ratio = m.Status == DownloadStatus.Completed ? 1.0 : Math.Clamp(m.ProgressPercent / 100.0, 0, 1);
            var bar = new Border
            {
                Background = m.Status == DownloadStatus.Completed ? completedBrush : accent,
                CornerRadius = new CornerRadius(2),
                RenderTransformOrigin = new System.Windows.Point(0, 0.5),
                RenderTransform = new ScaleTransform(ratio, 1)
            };
            SegmentsCanvasGrid.Children.Add(bar);
        }
    }

    private void OnDownloadAdded(DownloadItem item)
    {
        if (!_rowMap.ContainsKey(item.Id))
            _rowMap[item.Id] = new DownloadRowViewModel(item);
        ApplyFilter();
        RefreshSidebar();
    }

    private void OnDownloadUpdated(DownloadItem item)
    {
        if (_rowMap.TryGetValue(item.Id, out var vm))
            vm.Refresh();
        RefreshSidebar();
    }

    private void OnDownloadRemoved(string id)
    {
        _rowMap.Remove(id);
        ApplyFilter();
        RefreshSidebar();
    }

    private void OnDownloadCompleted(DownloadItem item)
    {
        if (_manager.Settings.PlaySoundOnComplete)
            WindowsIntegrationService.PlayCompletionSound();
        if (_manager.Settings.ShowNotifications)
            _tray.ShowNotification("Download Complete", item.FileName);
    }

    private void OnPostActionTriggered(PostDownloadAction action)
    {
        if (action == PostDownloadAction.None) return;
        if (action == PostDownloadAction.Exit)
        {
            ExitApplication();
            return;
        }
        var res = System.Windows.MessageBox.Show(
            this,
            $"All queued downloads are complete.\nExecute '{action}' now?",
            "Luka Downloader",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res == MessageBoxResult.Yes)
            WindowsIntegrationService.ExecutePostDownloadAction(action, ExitApplication);
    }

    private void OnBridgeMediaReceived(BridgeDownloadRequest req)
    {
        Dispatcher.Invoke(() =>
        {
            RestoreFromTray();
            var tab = DownloadManager.DetectProtocol(req.Url) == DownloadProtocol.Hls ? 0 : 1;
            OpenAddDialog(req.Url, tab, req.Referer, req.Cookies, req.UserAgent);
        });
    }

    private void OnBridgeTorrentReceived(BridgeDownloadRequest req)
    {
        Dispatcher.Invoke(() =>
        {
            RestoreFromTray();
            OpenAddDialog(req.Url, tab: 2, req.Referer, req.Cookies, req.UserAgent);
        });
    }

    private void OnBridgeGrabReceived(BridgeGrabRequest req)
    {
        Dispatcher.Invoke(() =>
        {
            RestoreFromTray();
            var dlg = new SiteGrabberDialog(_manager, req.PageUrl) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                foreach (var item in dlg.CreatedItems)
                    _manager.AddDownload(item, startNow: true);
            }
        });
    }

    private void OnClipboardUrlDetected(string url)
    {
        if (_manager.GetAllItems().Any(x => x.Url.Equals(url, StringComparison.OrdinalIgnoreCase)))
            return;
        RestoreFromTray();
        OpenAddDialog(url);
    }

    public void HandleCliArguments(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--url", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                OpenAddDialog(args[++i]);
            }
            else if (arg.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                RestoreFromTray();
                OpenAddDialog(arg, tab: 2);
            }
            else if (File.Exists(arg) && arg.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                OpenAddDialog(arg, tab: 2);
            }
        }
    }

    public void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private async void ExitApplication()
    {
        _exiting = true;
        _uiTimer.Stop();
        _bridge.Dispose();
        _clipboard.Dispose();
        _tray.Dispose();
        await _manager.DisposeAsync();
        System.Windows.Application.Current.Shutdown();
    }

    private List<DownloadItem> GetSelectedModels()
        => DownloadsGrid.SelectedItems.OfType<DownloadRowViewModel>().Select(x => x.Model).ToList();

    private void OpenAddDialog(string? initialUrl = null, int tab = 0, string? referer = null, string? cookies = null, string? ua = null)
    {
        var dlg = new AddDownloadDialog(_manager, initialUrl, tab, referer, cookies, ua) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            foreach (var item in dlg.CreatedItems)
                _manager.AddDownload(item, startNow: dlg.StartImmediately);
        }
    }

    private async void ToggleSpeedLimit()
    {
        _manager.Settings.GlobalSpeedLimitEnabled = !_manager.Settings.GlobalSpeedLimitEnabled;
        await _manager.UpdateSettingsAsync(_manager.Settings);
        RefreshSpeedLimitButton();
    }

    // Event Handlers
    private void AddUrl_Click(object sender, RoutedEventArgs e) => OpenAddDialog();
    private void VideoAdd_Click(object sender, RoutedEventArgs e) => OpenAddDialog(tab: 1);

    private void BatchAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new BatchAddDialog(_manager) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            foreach (var item in dlg.CreatedItems)
                _manager.AddDownload(item, startNow: true);
        }
    }

    private void SiteGrabber_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SiteGrabberDialog(_manager) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            foreach (var item in dlg.CreatedItems)
                _manager.AddDownload(item, startNow: true);
        }
    }

    private void TorrentsWindow_Click(object sender, RoutedEventArgs e)
    {
        var firstTorrent = GetSelectedModels().FirstOrDefault(x => x.Protocol == DownloadProtocol.Torrent);
        var win = new TorrentInfoWindow(_manager, firstTorrent?.Id) { Owner = this };
        win.Show();
    }

    private void TorrentDetails_Click(object sender, RoutedEventArgs e)
    {
        var first = GetSelectedModels().FirstOrDefault();
        var win = new TorrentInfoWindow(_manager, first?.Protocol == DownloadProtocol.Torrent ? first.Id : null) { Owner = this };
        win.Show();
    }

    private void Scheduler_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SchedulerDialog(_manager) { Owner = this };
        dlg.ShowDialog();
        RefreshSidebar();
    }

    private void ToggleSpeedLimit_Click(object sender, RoutedEventArgs e) => ToggleSpeedLimit();

    private void FileTypes_Click(object sender, RoutedEventArgs e)
    {
        var oldPort = _manager.Settings.BridgePort;
        var dlg = new SettingsDialog(_manager, initialTab: 2) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            SyncSelectorStates();
            RefreshLocalizedLabels();
            RefreshSpeedLimitButton();
            RefreshSidebar();
            if (_manager.Settings.BridgePort != oldPort)
                StartBridge();
        }
    }

    private void BrowserSetup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new BrowserSetupDialog(_manager, _bridge) { Owner = this };
        dlg.ShowDialog();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var oldPort = _manager.Settings.BridgePort;
        var dlg = new SettingsDialog(_manager) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            SyncSelectorStates();
            RefreshLocalizedLabels();
            RefreshSpeedLimitButton();
            RefreshSidebar();
            if (_manager.Settings.BridgePort != oldPort)
                StartBridge();
        }
    }

    private async void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        await ApplyThemeAsync(ThemeService.CycleNext(_manager.Settings.Theme));
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(4000).ConfigureAwait(false);
            if (_exiting) return;

            var updater = new SelfUpdater();
            var res = await updater.CheckForUpdatesAsync(_manager.Settings).ConfigureAwait(false);
            if (_exiting || !res.UpdateAvailable || string.IsNullOrWhiteSpace(res.InstallerUrl))
                return;

            Dispatcher.Invoke(() =>
            {
                if (_exiting) return;
                _tray.ShowNotification("Update Available", $"Luka Downloader v{res.LatestVersion} is available.");
                var answer = System.Windows.MessageBox.Show(
                    this,
                    $"Luka Downloader v{res.LatestVersion} is available!\nOpen the updater to view changes and install?",
                    "Update Available",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (answer == MessageBoxResult.Yes)
                {
                    var dlg = new AboutDialog(_manager, autoCheckOnOpen: false, onBeforeInstallExit: ExitApplication, preloadedUpdate: res) { Owner = this };
                    dlg.ShowDialog();
                }
            });
        }
        catch
        {
            // Silently ignore offline or transient errors during background startup check
        }
    }

    private void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AboutDialog(_manager, autoCheckOnOpen: true, onBeforeInstallExit: ExitApplication) { Owner = this };
        dlg.ShowDialog();
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AboutDialog(_manager, onBeforeInstallExit: ExitApplication) { Owner = this };
        dlg.ShowDialog();
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => ExitApplication();

    private void ResumeSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in GetSelectedModels()) _manager.StartOrResume(m.Id);
    }

    private void PauseSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in GetSelectedModels()) _manager.Pause(m.Id);
    }

    private void StopSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in GetSelectedModels()) _manager.Stop(m.Id);
    }

    private void ResumeAll_Click(object sender, RoutedEventArgs e) => _manager.ResumeAll();
    private void PauseAll_Click(object sender, RoutedEventArgs e) => _manager.PauseAll();

    private void DeleteSelected_Click(object sender, RoutedEventArgs e) => RemoveSelected(deleteFiles: false);
    private void DeleteWithFile_Click(object sender, RoutedEventArgs e) => RemoveSelected(deleteFiles: true);

    private void RemoveSelected(bool deleteFiles)
    {
        var selected = GetSelectedModels();
        if (selected.Count == 0) return;

        var loc = LocalizationService.Instance;
        var msg = deleteFiles
            ? $"Delete {selected.Count} download(s) AND remove their files from disk?"
            : loc["ConfirmDeleteMsg"];
        if (System.Windows.MessageBox.Show(this, msg, loc["ConfirmDeleteTitle"], MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        foreach (var m in selected) _manager.Remove(m.Id, deleteFiles);
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var first = GetSelectedModels().FirstOrDefault();
        if (first is not null) WindowsIntegrationService.OpenFile(first.FullPath);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var first = GetSelectedModels().FirstOrDefault();
        if (first is not null) WindowsIntegrationService.OpenContainingFolder(first.FullPath);
    }

    private void RefreshLink_Click(object sender, RoutedEventArgs e)
    {
        var first = GetSelectedModels().FirstOrDefault();
        if (first is null) return;
        var dlg = new PropertiesDialog(_manager, first, openChecksumTab: false) { Owner = this };
        dlg.ShowDialog();
    }

    private void VerifyChecksum_Click(object sender, RoutedEventArgs e)
    {
        var first = GetSelectedModels().FirstOrDefault();
        if (first is null) return;
        var dlg = new PropertiesDialog(_manager, first, openChecksumTab: true) { Owner = this };
        dlg.ShowDialog();
    }

    private void Properties_Click(object sender, RoutedEventArgs e)
    {
        var first = GetSelectedModels().FirstOrDefault();
        if (first is null) return;
        var dlg = new PropertiesDialog(_manager, first) { Owner = this };
        dlg.ShowDialog();
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        var urls = GetSelectedModels().Select(x => x.Url).ToList();
        if (urls.Count > 0)
            System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, urls));
    }

    private void CopyStatus_Click(object sender, RoutedEventArgs e) => CopySelectedDiagnostics();

    private void CopySelectedDiagnostics()
    {
        var selected = GetSelectedModels();
        if (selected.Count == 0) return;

        var reports = selected.Select(item => FormatDiagnostics(_manager, item));
        System.Windows.Clipboard.SetText(string.Join(Environment.NewLine + new string('=', 50) + Environment.NewLine, reports));
    }

    public static string FormatDiagnostics(DownloadManager manager, DownloadItem item)
    {
        var tools = manager.Tools.GetStatus();
        return
            $"Luka Downloader v{SelfUpdater.CurrentVersion}\n" +
            $"File Name: {(string.IsNullOrWhiteSpace(item.FileName) ? "(auto)" : item.FileName)}\n" +
            $"URL: {item.Url}\n" +
            $"Protocol: {item.Protocol} | Status: {item.Status}\n" +
            $"Size: {FormatUtils.FormatBytes(item.DownloadedBytes)} / {FormatUtils.FormatBytes(item.TotalBytes)} ({item.ProgressPercent:0.0}%)\n" +
            $"Format ID: {(string.IsNullOrWhiteSpace(item.VideoFormatId) ? "(default)" : item.VideoFormatId)} | AudioOnly: {item.AudioOnly}\n" +
            $"Resume Supported: {(item.SupportsResume ? "Yes" : "No")} | Segments: {item.Segments.Count}\n" +
            $"Category: {item.Category} | Queue: {item.QueueName}\n" +
            $"Save Path: {item.FullPath}\n" +
            $"Tools: yt-dlp={(tools.YtDlpInstalled ? "OK" : "Missing")}, deno={(tools.DenoInstalled ? "OK" : "Missing")}, ffmpeg={(tools.FfmpegInstalled ? $"OK ({FormatUtils.FormatBytes(tools.FfmpegSizeBytes)})" : $"Missing/Invalid ({FormatUtils.FormatBytes(tools.FfmpegSizeBytes)})")}" +
            (string.IsNullOrWhiteSpace(item.ErrorMessage) ? "" : $"\nError / Status Detail:\n{item.ErrorMessage}");
    }

    private void RowContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        MoveQueueMenu.Items.Clear();
        foreach (var q in _manager.Settings.Queues)
        {
            var mi = new System.Windows.Controls.MenuItem { Header = q.Name };
            mi.Click += (_, _) =>
            {
                foreach (var m in GetSelectedModels())
                    _manager.MoveToQueue(m.Id, q.Name);
                RefreshSidebar();
            };
            MoveQueueMenu.Items.Add(mi);
        }
    }

    private async void ImportList_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Download Lists (*.txt;*.ef2;*.json)|*.txt;*.ef2;*.json|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        var entries = await BatchListService.ImportFileAsync(dlg.FileName);
        foreach (var entry in entries)
        {
            _manager.AddDownload(new DownloadItem
            {
                Url = entry.Url,
                FileName = entry.FileName ?? string.Empty,
                Referer = entry.Referer,
                Cookies = entry.Cookies,
                UserAgent = entry.UserAgent,
                Username = entry.Username,
                Password = entry.Password,
                Protocol = DownloadManager.DetectProtocol(entry.Url)
            }, startNow: false);
        }
    }

    private async void ExportList_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Text List (*.txt)|*.txt|EF2 List (*.ef2)|*.ef2|JSON List (*.json)|*.json",
            FileName = "luka-downloads.ef2"
        };
        if (dlg.ShowDialog(this) != true) return;
        var entries = _manager.GetAllItems().Select(x => new BatchEntry
        {
            Url = x.Url,
            FileName = x.FileName,
            Referer = x.Referer,
            Cookies = x.Cookies,
            UserAgent = x.UserAgent
        });
        await BatchListService.ExportFileAsync(dlg.FileName, entries);
    }

    private void Sidebar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryList.SelectedItem is not SidebarItemViewModel item) return;
        QueueList.SelectedItem = null;
        _selectedQueueFilter = null;
        _selectedCategoryKey = item.Key;
        ApplyFilter();
    }

    private void QueueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QueueList.SelectedItem is not SidebarItemViewModel item) return;
        CategoryList.SelectedItem = null;
        _selectedQueueFilter = item.Key;
        ApplyFilter();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void DownloadsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => RenderSegmentsForSelected();

    private void DownloadsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var first = GetSelectedModels().FirstOrDefault();
        if (first is null) return;
        if (first.Protocol == DownloadProtocol.Torrent)
            TorrentDetails_Click(sender, e);
        else if (first.Status == DownloadStatus.Completed && File.Exists(first.FullPath))
            WindowsIntegrationService.OpenFile(first.FullPath);
        else
            Properties_Click(sender, e);
    }

    private void DownloadsGrid_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            RemoveSelected(deleteFiles: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            CopySelectedDiagnostics();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            DownloadsGrid_MouseDoubleClick(sender, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left));
            e.Handled = true;
        }
    }

    private void Window_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) || e.Data.GetDataPresent(System.Windows.DataFormats.Text)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(System.Windows.DataFormats.FileDrop);
            foreach (var file in files)
            {
                if (file.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                {
                    OpenAddDialog(file, tab: 2);
                }
                else if (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".ef2", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    var entries = await BatchListService.ImportFileAsync(file);
                    foreach (var entry in entries)
                        _manager.AddDownload(new DownloadItem { Url = entry.Url, Referer = entry.Referer, Cookies = entry.Cookies, Protocol = DownloadManager.DetectProtocol(entry.Url) }, startNow: false);
                }
            }
        }
        else if (e.Data.GetDataPresent(System.Windows.DataFormats.Text))
        {
            var text = (string)e.Data.GetData(System.Windows.DataFormats.Text);
            if (!string.IsNullOrWhiteSpace(text))
                OpenAddDialog(text.Trim());
        }
    }

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _manager.Settings.MinimizeToTray)
            Hide();
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting && _manager.Settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!_exiting)
        {
            e.Cancel = true;
            ExitApplication();
        }
    }
}
