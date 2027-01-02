using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartHome.Core.Events;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Persistence;

/// <summary>
/// A copy of the database once a day. Checked at startup and every hour, so a server that restarts often still makes one
/// copy a day. A failure is tried again every hour, the owner is told once a day.
/// </summary>
internal sealed class DatabaseBackupService(DatabaseCopies copies, DatabaseGate gate, HomeEventBus events, TimeProvider timeProvider,
                                            ILogger<DatabaseBackupService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private DateTimeOffset? reportedAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), timeProvider);

        do
        {
            try
            {
                await BackupIfDueAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "Backup of the database failed");
                Report(e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private void Report(Exception error)
    {
        var now = timeProvider.GetUtcNow();
        if (reportedAt is { } reported && (now - reported).Duration() < Interval)
            return;

        reportedAt = now;
        events.Publish(new ServerProblem(T($"No backup of the database: {error.Message}")));
    }

    private async Task BackupIfDueAsync(CancellationToken cancellationToken)
    {
        if (copies.LastOf(DatabaseCopies.Daily) is { } last && timeProvider.GetUtcNow() - last < Interval)
            return;

        using (await gate.EnterAsync(cancellationToken))
            copies.Create(DatabaseCopies.Daily);
    }
}
