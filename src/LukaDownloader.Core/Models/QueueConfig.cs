namespace LukaDownloader.Core.Models;

public enum ScheduleRepeatMode
{
    Once,
    Daily,
    Weekdays
}

public enum PostDownloadAction
{
    None,
    Exit,
    Sleep,
    Hibernate,
    Shutdown
}

public class QueueConfig
{
    public string Name { get; set; } = "Main Queue";
    public int MaxConcurrentDownloads { get; set; } = 3;
    public bool IsRunning { get; set; } = true;
    public bool ScheduleEnabled { get; set; }
    public bool StartTimeEnabled { get; set; }
    public TimeSpan StartTime { get; set; } = new(1, 0, 0);
    public bool StopTimeEnabled { get; set; }
    public TimeSpan StopTime { get; set; } = new(6, 0, 0);
    public ScheduleRepeatMode RepeatMode { get; set; } = ScheduleRepeatMode.Daily;
    public DateTime? OneTimeDate { get; set; }
    public PostDownloadAction PostAction { get; set; } = PostDownloadAction.None;
    public bool StopOnLastComplete { get; set; }
    public DateTime? LastTriggeredStartDate { get; set; }
    public DateTime? LastTriggeredStopDate { get; set; }
}
