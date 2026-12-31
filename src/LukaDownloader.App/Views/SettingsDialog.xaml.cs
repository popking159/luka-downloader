using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using LukaDownloader.App.Localization;
using LukaDownloader.App.Services;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

public sealed class CategoryEditRow
{
    public string Name { get; set; } = string.Empty;
    public string ExtensionsText { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
}

public partial class SettingsDialog : Window
{
    private readonly DownloadManager _manager;
    private readonly AppSettings _settings;
    private readonly ObservableCollection<CategoryEditRow> _categoryRows = [];

    public SettingsDialog(DownloadManager manager, int initialTab = 0)
    {
        InitializeComponent();
        _manager = manager;
        _settings = manager.Settings;

        SettingsTabs.SelectedIndex = Math.Clamp(initialTab, 0, SettingsTabs.Items.Count - 1);

        LangCombo.ItemsSource = LocalizationService.SupportedLanguages;
        LangCombo.DisplayMemberPath = "DisplayName";
        LangCombo.SelectedValuePath = "Code";
        LangCombo.SelectedValue = _settings.Language;

        ThemeCombo.ItemsSource = ThemeService.AvailableThemes;
        ThemeCombo.DisplayMemberPath = "DisplayName";
        ThemeCombo.SelectedValuePath = "Id";
        ThemeCombo.SelectedValue = ThemeService.NormalizeThemeId(_settings.Theme);

        AutostartCheck.IsChecked = _settings.StartWithWindows;
        ClipboardCheck.IsChecked = _settings.MonitorClipboard;
        MinTrayCheck.IsChecked = _settings.MinimizeToTray;
        CloseTrayCheck.IsChecked = _settings.CloseToTray;
        SoundCheck.IsChecked = _settings.PlaySoundOnComplete;
        NotifyCheck.IsChecked = _settings.ShowNotifications;

        MaxConnBox.Text = _settings.MaxConnectionsPerDownload.ToString();
        MaxConcBox.Text = _settings.MaxConcurrentDownloads.ToString();
        RetriesBox.Text = _settings.MaxRetries.ToString();
        TimeoutBox.Text = _settings.TimeoutSeconds.ToString();
        GlobalLimitCheck.IsChecked = _settings.GlobalSpeedLimitEnabled;
        GlobalLimitBox.Text = (_settings.GlobalSpeedLimitBytes / 1024).ToString();

        DefaultFolderBox.Text = _settings.DefaultDownloadFolder;
        LoadCategoryRows(_settings.Categories);
        CapturedExtensionsBox.Text = string.Join(", ", _settings.GetAllCapturedExtensions());

        ProxyEnabledCheck.IsChecked = _settings.ProxyEnabled;
        ProxyTypeCombo.SelectedIndex = (int)_settings.ProxyType;
        ProxyHostBox.Text = _settings.ProxyHost;
        ProxyPortBox.Text = _settings.ProxyPort.ToString();
        ProxyUserBox.Text = _settings.ProxyUsername ?? string.Empty;
        ProxyPassBox.Password = _settings.ProxyPassword ?? string.Empty;

        AutoUpdateCheck.IsChecked = _settings.AutoCheckUpdates;
        AutoToolsCheck.IsChecked = _settings.AutoUpdateTools;
        BridgePortBox.Text = _settings.BridgePort.ToString();

        RefreshToolsStatus();
    }

    private void LoadCategoryRows(IEnumerable<CategoryRule> rules)
    {
        _categoryRows.Clear();
        foreach (var r in rules)
        {
            _categoryRows.Add(new CategoryEditRow
            {
                Name = r.Name,
                ExtensionsText = string.Join(", ", r.Extensions),
                FolderPath = r.FolderPath
            });
        }
        CategoryGrid.ItemsSource = _categoryRows;
        RefreshCategoryCombo();
    }

    private void RefreshCategoryCombo()
    {
        CustomCategoryCombo.ItemsSource = _categoryRows.Select(r => r.Name).ToList();
        if (CustomCategoryCombo.SelectedIndex < 0 && _categoryRows.Count > 0)
            CustomCategoryCombo.Text = "Custom";
    }

    private void AddFileType_Click(object sender, RoutedEventArgs e)
    {
        var categoryName = CustomCategoryCombo.Text?.Trim() ?? string.Empty;
        var parsedExts = FilenameResolver.ParseExtensions(CustomExtsBox.Text);
        if (parsedExts.Count == 0)
        {
            FileTypeFeedbackText.Text = "Enter at least one file extension (e.g. .pkg, .ipk, .bin).";
            return;
        }
        if (string.IsNullOrWhiteSpace(categoryName))
            categoryName = "Custom";

        var existing = _categoryRows.FirstOrDefault(r => r.Name.Equals(categoryName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            var merged = FilenameResolver.ParseExtensions(existing.ExtensionsText)
                .Concat(parsedExts)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            existing.ExtensionsText = string.Join(", ", merged);
            if (!string.IsNullOrWhiteSpace(CustomFolderBox.Text))
                existing.FolderPath = CustomFolderBox.Text.Trim();
            CategoryGrid.Items.Refresh();
            FileTypeFeedbackText.Text = $"Added {string.Join(", ", parsedExts)} to '{existing.Name}'.";
        }
        else
        {
            var folder = string.IsNullOrWhiteSpace(CustomFolderBox.Text)
                ? Path.Combine(string.IsNullOrWhiteSpace(DefaultFolderBox.Text) ? _settings.DefaultDownloadFolder : DefaultFolderBox.Text.Trim(), FilenameResolver.Sanitize(categoryName))
                : CustomFolderBox.Text.Trim();
            _categoryRows.Add(new CategoryEditRow
            {
                Name = categoryName,
                ExtensionsText = string.Join(", ", parsedExts),
                FolderPath = folder
            });
            RefreshCategoryCombo();
            FileTypeFeedbackText.Text = $"Created category '{categoryName}' with {string.Join(", ", parsedExts)}.";
        }

        // Also append to Auto-Captured File Types (Clipboard & Browser Extension)
        var captured = FilenameResolver.ParseExtensions(CapturedExtensionsBox.Text)
            .Concat(parsedExts)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        CapturedExtensionsBox.Text = string.Join(", ", captured);

        CustomExtsBox.Clear();
        CustomFolderBox.Clear();
    }

    private void RemoveCategory_Click(object sender, RoutedEventArgs e)
    {
        if (CategoryGrid.SelectedItem is not CategoryEditRow row) return;
        _categoryRows.Remove(row);
        RefreshCategoryCombo();
        FileTypeFeedbackText.Text = $"Removed category '{row.Name}'.";
    }

    private void ResetCategories_Click(object sender, RoutedEventArgs e)
    {
        var baseFolder = string.IsNullOrWhiteSpace(DefaultFolderBox.Text) ? _settings.DefaultDownloadFolder : DefaultFolderBox.Text.Trim();
        LoadCategoryRows(CategoryRule.CreateDefaults(baseFolder));
        SyncCapturedFromCategories();
        FileTypeFeedbackText.Text = "Default categories restored.";
    }

    private void SyncCapturedFromCategories_Click(object sender, RoutedEventArgs e)
    {
        SyncCapturedFromCategories();
        FileTypeFeedbackText.Text = "Auto-capture list synced from all categories.";
    }

    private void SyncCapturedFromCategories()
    {
        var existing = FilenameResolver.ParseExtensions(CapturedExtensionsBox.Text);
        var fromCats = _categoryRows.SelectMany(r => FilenameResolver.ParseExtensions(r.ExtensionsText));
        var merged = existing.Concat(fromCats).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        CapturedExtensionsBox.Text = string.Join(", ", merged);
    }

    private void BrowseCustomFolder_Click(object sender, RoutedEventArgs e)
    {
        var picked = WindowsIntegrationService.PickFolder(
            string.IsNullOrWhiteSpace(CustomFolderBox.Text) ? DefaultFolderBox.Text : CustomFolderBox.Text,
            "Select folder for this category");
        if (!string.IsNullOrWhiteSpace(picked))
            CustomFolderBox.Text = picked;
    }

    private void RefreshToolsStatus()
    {
        var st = _manager.Tools.GetStatus();
        YtDlpStatusText.Text = $"yt-dlp.exe: {(st.YtDlpInstalled ? "Installed" : "Not installed")}";
        DenoStatusText.Text = $"deno.exe (YouTube JS runtime): {(st.DenoInstalled ? "Installed" : "Not installed")}";
        var ffDetail = st.FfmpegInstalled
            ? $"Installed ({FormatUtils.FormatBytes(st.FfmpegSizeBytes)})"
            : (st.FfmpegSizeBytes > 0 ? $"Invalid/Incomplete ({FormatUtils.FormatBytes(st.FfmpegSizeBytes)}) — click Update" : "Not installed");
        FfmpegStatusText.Text = $"ffmpeg.exe (static): {ffDetail}";
    }

    private void BrowseDefault_Click(object sender, RoutedEventArgs e)
    {
        var picked = WindowsIntegrationService.PickFolder(DefaultFolderBox.Text, "Select default download folder");
        if (!string.IsNullOrWhiteSpace(picked))
            DefaultFolderBox.Text = picked;
    }

    private async void UpdateYtDlp_Click(object sender, RoutedEventArgs e)
    {
        UpdateYtDlpBtn.IsEnabled = false;
        try
        {
            await _manager.Tools.UpdateYtDlpAsync(_settings, new Progress<string>(m => ToolLogText.Text = m));
            RefreshToolsStatus();
        }
        catch (Exception ex)
        {
            ToolLogText.Text = $"yt-dlp update failed: {ex.Message}";
        }
        finally
        {
            UpdateYtDlpBtn.IsEnabled = true;
        }
    }

    private async void UpdateDeno_Click(object sender, RoutedEventArgs e)
    {
        UpdateDenoBtn.IsEnabled = false;
        try
        {
            await _manager.Tools.UpdateDenoAsync(_settings, new Progress<string>(m => ToolLogText.Text = m));
            RefreshToolsStatus();
        }
        catch (Exception ex)
        {
            ToolLogText.Text = $"Deno update failed: {ex.Message}";
        }
        finally
        {
            UpdateDenoBtn.IsEnabled = true;
        }
    }

    private async void UpdateFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        UpdateFfmpegBtn.IsEnabled = false;
        try
        {
            await _manager.Tools.UpdateFfmpegAsync(_settings, new Progress<string>(m => ToolLogText.Text = m));
            RefreshToolsStatus();
        }
        catch (Exception ex)
        {
            ToolLogText.Text = $"FFmpeg update failed: {ex.Message}";
        }
        finally
        {
            UpdateFfmpegBtn.IsEnabled = true;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (LangCombo.SelectedValue is string lang) _settings.Language = lang;
        if (ThemeCombo.SelectedValue is string themeId) _settings.Theme = themeId;

        _settings.StartWithWindows = AutostartCheck.IsChecked == true;
        _settings.MonitorClipboard = ClipboardCheck.IsChecked == true;
        _settings.MinimizeToTray = MinTrayCheck.IsChecked == true;
        _settings.CloseToTray = CloseTrayCheck.IsChecked == true;
        _settings.PlaySoundOnComplete = SoundCheck.IsChecked == true;
        _settings.ShowNotifications = NotifyCheck.IsChecked == true;

        if (int.TryParse(MaxConnBox.Text, out var mc)) _settings.MaxConnectionsPerDownload = Math.Clamp(mc, 1, 32);
        if (int.TryParse(MaxConcBox.Text, out var conc)) _settings.MaxConcurrentDownloads = Math.Clamp(conc, 1, 20);
        if (int.TryParse(RetriesBox.Text, out var rt)) _settings.MaxRetries = Math.Clamp(rt, 1, 20);
        if (int.TryParse(TimeoutBox.Text, out var to)) _settings.TimeoutSeconds = Math.Clamp(to, 5, 300);

        _settings.GlobalSpeedLimitEnabled = GlobalLimitCheck.IsChecked == true;
        if (long.TryParse(GlobalLimitBox.Text, out var lim)) _settings.GlobalSpeedLimitBytes = Math.Max(0, lim) * 1024;

        if (!string.IsNullOrWhiteSpace(DefaultFolderBox.Text))
            _settings.DefaultDownloadFolder = DefaultFolderBox.Text.Trim();

        // Save updated categories & custom file types
        _settings.Categories = _categoryRows
            .Where(r => !string.IsNullOrWhiteSpace(r.Name))
            .Select(r => new CategoryRule
            {
                Name = r.Name.Trim(),
                FolderPath = string.IsNullOrWhiteSpace(r.FolderPath)
                    ? Path.Combine(_settings.DefaultDownloadFolder, FilenameResolver.Sanitize(r.Name.Trim()))
                    : r.FolderPath.Trim(),
                Extensions = FilenameResolver.ParseExtensions(r.ExtensionsText)
            })
            .ToList();

        // Save auto-captured extensions (union with category extensions)
        var captured = FilenameResolver.ParseExtensions(CapturedExtensionsBox.Text)
            .Concat(_settings.Categories.SelectMany(c => c.Extensions))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _settings.ClipboardExtensions = captured;

        _settings.ProxyEnabled = ProxyEnabledCheck.IsChecked == true;
        _settings.ProxyType = (ProxyType)Math.Clamp(ProxyTypeCombo.SelectedIndex, 0, 1);
        _settings.ProxyHost = ProxyHostBox.Text.Trim();
        if (int.TryParse(ProxyPortBox.Text, out var pp)) _settings.ProxyPort = Math.Clamp(pp, 1, 65535);
        _settings.ProxyUsername = string.IsNullOrWhiteSpace(ProxyUserBox.Text) ? null : ProxyUserBox.Text.Trim();
        _settings.ProxyPassword = string.IsNullOrEmpty(ProxyPassBox.Password) ? null : ProxyPassBox.Password;

        _settings.AutoCheckUpdates = AutoUpdateCheck.IsChecked == true;
        _settings.AutoUpdateTools = AutoToolsCheck.IsChecked == true;
        if (int.TryParse(BridgePortBox.Text, out var bp)) _settings.BridgePort = Math.Clamp(bp, 1024, 65535);

        await _manager.UpdateSettingsAsync(_settings);
        BrowserExtensionService.SyncBridgeConfig(_settings.BridgePort, _settings.BridgeToken, _settings.GetAllCapturedExtensions());
        WindowsIntegrationService.SetAutostart(_settings.StartWithWindows);
        LocalizationService.Instance.CurrentLanguage = _settings.Language;
        ThemeService.Apply(_settings.Theme);

        DialogResult = true;
    }

    private void CheckAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AboutDialog(_manager, autoCheckOnOpen: true) { Owner = this };
        dlg.ShowDialog();
    }
}
