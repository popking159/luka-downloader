using System.Drawing;
using System.IO;
using System.Windows.Forms;
using LukaDownloader.App.Localization;

namespace LukaDownloader.App.Services;

public sealed class SystemTrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _showItem;
    private readonly ToolStripMenuItem _addUrlItem;
    private readonly ToolStripMenuItem _pauseAllItem;
    private readonly ToolStripMenuItem _resumeAllItem;
    private readonly ToolStripMenuItem _speedLimitItem;
    private readonly ToolStripMenuItem _exitItem;

    public event Action? ShowRequested;
    public event Action? AddUrlRequested;
    public event Action? PauseAllRequested;
    public event Action? ResumeAllRequested;
    public event Action? ToggleSpeedLimitRequested;
    public event Action? ExitRequested;

    public SystemTrayService()
    {
        _menu = new ContextMenuStrip();
        _showItem = new ToolStripMenuItem();
        _addUrlItem = new ToolStripMenuItem();
        _pauseAllItem = new ToolStripMenuItem();
        _resumeAllItem = new ToolStripMenuItem();
        _speedLimitItem = new ToolStripMenuItem();
        _exitItem = new ToolStripMenuItem();

        _showItem.Click += (_, _) => ShowRequested?.Invoke();
        _addUrlItem.Click += (_, _) => AddUrlRequested?.Invoke();
        _pauseAllItem.Click += (_, _) => PauseAllRequested?.Invoke();
        _resumeAllItem.Click += (_, _) => ResumeAllRequested?.Invoke();
        _speedLimitItem.Click += (_, _) => ToggleSpeedLimitRequested?.Invoke();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.AddRange([
            _showItem,
            new ToolStripSeparator(),
            _addUrlItem,
            _pauseAllItem,
            _resumeAllItem,
            _speedLimitItem,
            new ToolStripSeparator(),
            _exitItem
        ]);

        Icon icon = LoadAppIcon();

        _notifyIcon = new NotifyIcon
        {
            Icon = icon,
            Text = "Luka Downloader",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke();

        RefreshLabels();
    }

    public void RefreshLabels(bool speedLimitEnabled = false)
    {
        var loc = LocalizationService.Instance;
        _showItem.Text = loc["ShowWindow"];
        _addUrlItem.Text = loc["AddUrl"];
        _pauseAllItem.Text = loc["PauseAll"];
        _resumeAllItem.Text = loc["ResumeAll"];
        _speedLimitItem.Text = $"{loc["SpeedLimit"]}: {(speedLimitEnabled ? loc["On"] : loc["Off"])}";
        _speedLimitItem.Checked = speedLimitEnabled;
        _exitItem.Text = loc["Exit"];
    }

    public void ShowNotification(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(3500, title, message, icon);
        }
        catch
        {
            // Ignore notification errors on headless sessions
        }
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/luka.ico"));
            if (res?.Stream is not null)
            {
                using var stream = res.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
            // Fall through to executable icon
        }

        try
        {
            if (!string.IsNullOrEmpty(Environment.ProcessPath) && Icon.ExtractAssociatedIcon(Environment.ProcessPath) is { } embedded)
                return embedded;
        }
        catch
        {
            // Fall through to system icon
        }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
