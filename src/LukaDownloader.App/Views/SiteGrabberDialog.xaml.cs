using System.Windows;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

public partial class SiteGrabberDialog : Window
{
    private readonly DownloadManager _manager;
    private readonly SiteGrabber _grabber = new();
    private List<GrabberResult> _results = [];

    public List<DownloadItem> CreatedItems { get; } = [];

    public SiteGrabberDialog(DownloadManager manager, string? initialUrl = null)
    {
        InitializeComponent();
        _manager = manager;
        if (!string.IsNullOrWhiteSpace(initialUrl))
            UrlBox.Text = initialUrl;
    }

    private async void CrawlBtn_Click(object sender, RoutedEventArgs e)
    {
        var url = UrlBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            System.Windows.MessageBox.Show(this, "Enter a valid webpage URL.", "Site Grabber", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        CrawlBtn.IsEnabled = false;
        var depth = DepthCombo.SelectedIndex + 1;
        HashSet<string>? extFilter = null;
        if (!string.IsNullOrWhiteSpace(ExtFilterBox.Text))
        {
            extFilter = ExtFilterBox.Text
                .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.StartsWith('.') ? x.ToLowerInvariant() : "." + x.ToLowerInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var progress = new Progress<string>(msg => StatusText.Text = msg);
            _results = await _grabber.CrawlAsync(url, _manager.Settings, new GrabberOptions
            {
                MaxDepth = depth,
                SameDomainOnly = SameDomainCheck.IsChecked == true,
                ExtensionFilter = extFilter
            }, progress);
            ResultsGrid.ItemsSource = null;
            ResultsGrid.ItemsSource = _results;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            CrawlBtn.IsEnabled = true;
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _results) r.IsSelected = true;
        ResultsGrid.Items.Refresh();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _results) r.IsSelected = false;
        ResultsGrid.Items.Refresh();
    }

    private void QueueSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = _results.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0)
        {
            System.Windows.MessageBox.Show(this, "Select at least one file.", "Site Grabber", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        foreach (var r in selected)
        {
            CreatedItems.Add(new DownloadItem
            {
                Url = r.Url,
                FileName = r.FileName,
                Category = r.Category,
                Referer = r.SourcePage,
                Protocol = DownloadManager.DetectProtocol(r.Url),
                ConnectionCount = _manager.Settings.MaxConnectionsPerDownload
            });
        }
        DialogResult = true;
    }
}
