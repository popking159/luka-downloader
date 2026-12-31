using System.Windows;
using System.Windows.Controls;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.Views;

public partial class SchedulerDialog : Window
{
    private readonly DownloadManager _manager;
    private readonly List<QueueConfig> _queues;
    private QueueConfig? _selected;

    public SchedulerDialog(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;
        _queues = manager.Settings.Queues.Select(q => new QueueConfig
        {
            Name = q.Name,
            MaxConcurrentDownloads = q.MaxConcurrentDownloads,
            IsRunning = q.IsRunning,
            ScheduleEnabled = q.ScheduleEnabled,
            StartTimeEnabled = q.StartTimeEnabled,
            StartTime = q.StartTime,
            StopTimeEnabled = q.StopTimeEnabled,
            StopTime = q.StopTime,
            RepeatMode = q.RepeatMode,
            PostAction = q.PostAction
        }).ToList();

        RefreshList();
        if (_queues.Count > 0) QueueList.SelectedIndex = 0;
    }

    private void RefreshList()
    {
        QueueList.ItemsSource = null;
        QueueList.ItemsSource = _queues;
        QueueList.DisplayMemberPath = nameof(QueueConfig.Name);
    }

    private void CommitSelected()
    {
        if (_selected is null) return;
        if (!string.IsNullOrWhiteSpace(NameBox.Text)) _selected.Name = NameBox.Text.Trim();
        if (int.TryParse(MaxConcBox.Text, out var mc)) _selected.MaxConcurrentDownloads = Math.Clamp(mc, 1, 20);
        _selected.IsRunning = IsRunningCheck.IsChecked == true;
        _selected.ScheduleEnabled = ScheduleEnabledCheck.IsChecked == true;
        _selected.StartTimeEnabled = StartTimeCheck.IsChecked == true;
        if (TimeSpan.TryParse(StartTimeBox.Text, out var st)) _selected.StartTime = st;
        _selected.StopTimeEnabled = StopTimeCheck.IsChecked == true;
        if (TimeSpan.TryParse(StopTimeBox.Text, out var sp)) _selected.StopTime = sp;
        _selected.RepeatMode = (ScheduleRepeatMode)Math.Clamp(RepeatCombo.SelectedIndex, 0, 2);
        _selected.PostAction = (PostDownloadAction)Math.Clamp(PostActionCombo.SelectedIndex, 0, 4);
    }

    private void QueueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CommitSelected();
        _selected = QueueList.SelectedItem as QueueConfig;
        if (_selected is null) return;

        NameBox.Text = _selected.Name;
        MaxConcBox.Text = _selected.MaxConcurrentDownloads.ToString();
        IsRunningCheck.IsChecked = _selected.IsRunning;
        ScheduleEnabledCheck.IsChecked = _selected.ScheduleEnabled;
        StartTimeCheck.IsChecked = _selected.StartTimeEnabled;
        StartTimeBox.Text = _selected.StartTime.ToString(@"hh\:mm");
        StopTimeCheck.IsChecked = _selected.StopTimeEnabled;
        StopTimeBox.Text = _selected.StopTime.ToString(@"hh\:mm");
        RepeatCombo.SelectedIndex = (int)_selected.RepeatMode;
        PostActionCombo.SelectedIndex = (int)_selected.PostAction;
    }

    private void AddQueue_Click(object sender, RoutedEventArgs e)
    {
        CommitSelected();
        var q = new QueueConfig { Name = $"Queue {_queues.Count + 1}", MaxConcurrentDownloads = 2, IsRunning = false };
        _queues.Add(q);
        RefreshList();
        QueueList.SelectedItem = q;
    }

    private void RemoveQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _queues.Count <= 1) return;
        _queues.Remove(_selected);
        _selected = null;
        RefreshList();
        QueueList.SelectedIndex = 0;
    }

    private async void StartNow_Click(object sender, RoutedEventArgs e)
    {
        CommitSelected();
        if (_selected is null) return;
        _selected.IsRunning = true;
        _manager.Settings.Queues = _queues;
        await _manager.UpdateSettingsAsync(_manager.Settings);
        _manager.StartQueue(_selected.Name);
        DialogResult = true;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        CommitSelected();
        _manager.Settings.Queues = _queues;
        await _manager.UpdateSettingsAsync(_manager.Settings);
        DialogResult = true;
    }
}
