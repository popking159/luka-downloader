using System.ComponentModel;
using System.Runtime.CompilerServices;
using LukaDownloader.App.Localization;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.App.ViewModels;

public sealed class DownloadRowViewModel : INotifyPropertyChanged
{
    public DownloadItem Model { get; }

    public DownloadRowViewModel(DownloadItem model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string Url => Model.Url;
    public string FileName => string.IsNullOrWhiteSpace(Model.FileName) ? Model.Url : Model.FileName;
    public string SizeText => Model.TotalBytes > 0 ? FormatUtils.FormatBytes(Model.TotalBytes) : (Model.DownloadedBytes > 0 ? FormatUtils.FormatBytes(Model.DownloadedBytes) : "—");
    public string StatusText => Model.Status switch
    {
        DownloadStatus.Queued => LocalizationService.Instance["StatusQueued"],
        DownloadStatus.Probing => LocalizationService.Instance["StatusProbing"],
        DownloadStatus.Downloading => LocalizationService.Instance["StatusDownloading"],
        DownloadStatus.Merging => LocalizationService.Instance["StatusMerging"],
        DownloadStatus.Paused => LocalizationService.Instance["StatusPaused"],
        DownloadStatus.Completed => LocalizationService.Instance["StatusCompleted"],
        DownloadStatus.Error => string.IsNullOrWhiteSpace(Model.ErrorMessage) ? LocalizationService.Instance["StatusError"] : $"{LocalizationService.Instance["StatusError"]}: {Model.ErrorMessage}",
        DownloadStatus.Stopped => LocalizationService.Instance["StatusStopped"],
        _ => Model.Status.ToString()
    };

    public double ProgressPercent => Model.ProgressPercent;
    public string ProgressLabel => $"{ProgressPercent:0.0}%";
    public string SpeedText => Model.Status == DownloadStatus.Downloading ? FormatUtils.FormatSpeed(Model.SpeedBytesPerSec) : "—";
    public string EtaText => Model.Status == DownloadStatus.Downloading ? FormatUtils.FormatEta(Model.EtaSeconds) : "—";
    public string ConnectionsText => Model.Protocol == DownloadProtocol.Torrent
        ? $"{Model.TorrentSeeds}/{Model.TorrentPeers}"
        : (Model.ActiveConnections > 0 ? $"{Model.ActiveConnections}/{Model.ConnectionCount}" : $"{Model.ConnectionCount}");
    public string Category => Model.Category;
    public string QueueName => Model.QueueName;
    public string DateAddedText => Model.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh()
    {
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressLabel));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
        OnPropertyChanged(nameof(ConnectionsText));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(QueueName));
        OnPropertyChanged(nameof(Url));
    }

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
