using SmartHome.Core.Events;

namespace SmartHome.Persistence;

/// <summary>
/// Whether the database saves. The house works from memory without it, so a full disk would show only after a restart - with the
/// vacation, the schedules and the choices of the owner as they were before it. The owner is told once, and once more when it
/// saves again.
/// </summary>
internal sealed class DatabaseHealth(HomeEventBus events, TimeProvider timeProvider)
{
    /// <summary> A disk on the edge fails every other time: one outage an hour is enough to know. </summary>
    public static readonly TimeSpan ReportInterval = TimeSpan.FromHours(1);

    private readonly Lock sync = new();

    // By the monotonic clock.
    private long? reportedAt;
    private bool isReported;

    public void OnFailed(Exception error)
    {
        lock (sync)
        {
            if (isReported || reportedAt is { } last && timeProvider.GetElapsedTime(last) < ReportInterval)
                return;

            isReported = true;
            reportedAt = timeProvider.GetTimestamp();
            events.Publish(new StorageUnavailable((error.InnerException ?? error).Message.TrimEnd('.')));
        }
    }

    public void OnSaved()
    {
        lock (sync)
        {
            if (!isReported)
                return;

            isReported = false;
            events.Publish(new StorageAvailable(timeProvider.GetElapsedTime(reportedAt!.Value)));
        }
    }
}
