using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class SchedulerService : IDisposable
{
    private readonly Func<IReadOnlyList<QueueConfig>> _getQueues;
    private readonly Action<QueueConfig> _onStartQueue;
    private readonly Action<QueueConfig> _onStopQueue;
    private readonly Func<DateTime> _clock;
    private Timer? _timer;

    public SchedulerService(
        Func<IReadOnlyList<QueueConfig>> getQueues,
        Action<QueueConfig> onStartQueue,
        Action<QueueConfig> onStopQueue,
        Func<DateTime>? clock = null)
    {
        _getQueues = getQueues;
        _onStartQueue = onStartQueue;
        _onStopQueue = onStopQueue;
        _clock = clock ?? (() => DateTime.Now);
    }

    public void Start()
    {
        _timer ??= new Timer(_ => CheckSchedules(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void CheckSchedules()
    {
        var now = _clock();
        foreach (var q in _getQueues())
        {
            if (!q.ScheduleEnabled) continue;

            if (ShouldTrigger(q, now, q.StartTimeEnabled, q.StartTime, q.LastTriggeredStartDate))
            {
                q.LastTriggeredStartDate = now.Date;
                q.IsRunning = true;
                _onStartQueue(q);
            }

            if (ShouldTrigger(q, now, q.StopTimeEnabled, q.StopTime, q.LastTriggeredStopDate))
            {
                q.LastTriggeredStopDate = now.Date;
                q.IsRunning = false;
                _onStopQueue(q);
            }
        }
    }

    public static bool ShouldTrigger(
        QueueConfig queue,
        DateTime now,
        bool timeEnabled,
        TimeSpan targetTime,
        DateTime? lastTriggeredDate)
    {
        if (!queue.ScheduleEnabled || !timeEnabled) return false;
        if (lastTriggeredDate.HasValue && lastTriggeredDate.Value.Date == now.Date) return false;

        switch (queue.RepeatMode)
        {
            case ScheduleRepeatMode.Once:
                if (queue.OneTimeDate.HasValue && queue.OneTimeDate.Value.Date != now.Date)
                    return false;
                break;
            case ScheduleRepeatMode.Weekdays:
                if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                    return false;
                break;
            case ScheduleRepeatMode.Daily:
            default:
                break;
        }

        // Trigger within a 2-minute window after targetTime so timer jitter never misses it
        var diff = now.TimeOfDay - targetTime;
        return diff >= TimeSpan.Zero && diff <= TimeSpan.FromMinutes(2);
    }

    public void Dispose()
    {
        Stop();
    }
}
