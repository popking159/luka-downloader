using System.Windows;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

public partial class BatchAddDialog : Window
{
    private readonly DownloadManager _manager;
    private List<BatchEntry> _entries = [];

    public List<DownloadItem> CreatedItems { get; } = [];

    public BatchAddDialog(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;
        QueueCombo.ItemsSource = manager.Settings.Queues.Select(q => q.Name).ToList();
        QueueCombo.SelectedIndex = 0;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        _entries = BatchListService.ParseText(InputBox.Text);
        PreviewList.ItemsSource = _entries.Select(x => x.Url).ToList();
        CountText.Text = $"{_entries.Count} URL(s)";
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Download Lists (*.txt;*.ef2;*.json)|*.txt;*.ef2;*.json|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _entries = await BatchListService.ImportFileAsync(dlg.FileName);
            PreviewList.ItemsSource = _entries.Select(x => x.Url).ToList();
            InputBox.Text = string.Join(Environment.NewLine, _entries.Select(x => x.Url));
            CountText.Text = $"Imported {_entries.Count} URL(s)";
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "Import Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_entries.Count == 0) _entries = BatchListService.ParseText(InputBox.Text);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Text List (*.txt)|*.txt|EF2 List (*.ef2)|*.ef2|JSON List (*.json)|*.json",
            FileName = "luka-downloads.txt"
        };
        if (dlg.ShowDialog(this) != true) return;
        await BatchListService.ExportFileAsync(dlg.FileName, _entries);
        CountText.Text = $"Exported {_entries.Count} URL(s)";
    }

    private void AddAll_Click(object sender, RoutedEventArgs e)
    {
        if (_entries.Count == 0)
            _entries = BatchListService.ParseText(InputBox.Text);

        if (_entries.Count == 0)
        {
            System.Windows.MessageBox.Show(this, "No valid URLs to add.", "Batch Add", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var queue = QueueCombo.SelectedItem?.ToString() ?? "Main Queue";
        foreach (var entry in _entries)
        {
            CreatedItems.Add(new DownloadItem
            {
                Url = entry.Url,
                FileName = string.IsNullOrWhiteSpace(entry.FileName) ? string.Empty : FilenameResolver.Sanitize(entry.FileName),
                Referer = entry.Referer,
                Cookies = entry.Cookies,
                UserAgent = entry.UserAgent,
                Username = entry.Username,
                Password = entry.Password,
                QueueName = queue,
                Protocol = DownloadManager.DetectProtocol(entry.Url),
                ConnectionCount = _manager.Settings.MaxConnectionsPerDownload
            });
        }
        DialogResult = true;
    }
}
