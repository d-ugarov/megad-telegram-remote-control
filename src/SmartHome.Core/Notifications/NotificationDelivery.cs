using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartHome.Core.Home;
using System.Globalization;
using System.Threading.Channels;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Notifications;

/// <summary>
/// Where the notifications go: Telegram. The channel decides how to show them (where, with or without a sound, what to do
/// with the buttons). Not the log: the log is files for diagnostics.
/// </summary>
public interface INotificationChannel
{
    /// <summary> Does not hang: a channel that neither delivers nor refuses for long is <see cref="NotificationDeliveryStatus.Unreachable"/>. </summary>
    Task<NotificationDelivery> SendAsync(Notification notification, CancellationToken cancellationToken);
}

/// <param name="Error"> Null when delivered. </param>
public sealed record NotificationDelivery(NotificationDeliveryStatus Status, Exception? Error = null)
{
    public static readonly NotificationDelivery Delivered = new(NotificationDeliveryStatus.Delivered);
}

public enum NotificationDeliveryStatus
{
    Delivered,

    /// <summary> The channel is down (the network, the proxy, the service): the same message may get through later. </summary>
    Unreachable,

    /// <summary> The channel refused the message itself: sending it again changes nothing. </summary>
    Rejected,
}

/// <summary>
/// Notifications wait for delivery here, apart from the event bus: a slow or unreachable channel does not hold up the other
/// handlers. When it is down for long, the oldest messages are dropped instead of piling up.
/// </summary>
internal sealed class NotificationQueue
{
    private const int Capacity = 1000;

    private readonly Channel<Undelivered> ordinary;
    private readonly Channel<Undelivered> important;
    private readonly TimeProvider timeProvider;

    public NotificationQueue(TimeProvider timeProvider, ILogger<NotificationQueue> logger)
    {
        this.timeProvider = timeProvider;
        ordinary = Create();
        important = Create();

        Channel<Undelivered> Create() => Channel.CreateBounded<Undelivered>(
            new BoundedChannelOptions(Capacity) {FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true},
            x => logger.LogWarning("Notification dropped, the queue is full: {Text}", x.Notification.Text));
    }

    public ChannelReader<Undelivered> Ordinary => ordinary.Reader;

    /// <summary> Sent apart from the rest: a leak does not wait behind presses of the switches. </summary>
    public ChannelReader<Undelivered> Important => important.Reader;

    public void Enqueue(Notification notification) =>
        (notification.IsImportant ? important : ordinary).Writer.TryWrite(new Undelivered(notification, timeProvider.GetTimestamp()));

    /// <param name="Since"> <see cref="TimeProvider.GetTimestamp"/>: the clock may be corrected by days after a power cut. </param>
    public sealed record Undelivered(Notification Notification, long Since);
}

/// <summary>
/// Sends the queues. An ordinary message is sent once, as in <c>master</c>; an important one (<see cref="Notification.IsImportant"/>)
/// that did not get through because the channel is down is sent again until it does, for <see cref="RetryFor"/>: a leak must not go
/// unnoticed because the proxy blinked. It says when it happened. The important ones go strictly in order - "the database saves
/// again" before "does not save" would tell the opposite. A restart of the server loses what has not been sent.
/// </summary>
internal sealed class NotificationSender(NotificationQueue queue, INotificationChannel channel, HouseClock clock, TimeProvider timeProvider, ILogger<NotificationSender> logger)
    : BackgroundService
{
    public static readonly TimeSpan RetryFor = TimeSpan.FromHours(24);

    /// <summary> A message that has waited longer says when it happened. </summary>
    private static readonly TimeSpan lateAfter = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan firstRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan maxRetryDelay = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(SendOrdinaryAsync(stoppingToken), SendImportantAsync(stoppingToken));

    private async Task SendOrdinaryAsync(CancellationToken stoppingToken)
    {
        await foreach (var (notification, _) in queue.Ordinary.ReadAllAsync(stoppingToken))
            await SendAsync(notification, stoppingToken);
    }

    private async Task SendImportantAsync(CancellationToken stoppingToken)
    {
        await foreach (var (notification, since) in queue.Important.ReadAllAsync(stoppingToken))
        {
            var delay = firstRetryDelay;

            // Once one message is through, the rest follow without a pause.
            for (var isRepeat = false;; isRepeat = true)
            {
                var isLate = isRepeat || timeProvider.GetElapsedTime(since) > lateAfter;
                var message = isLate ? notification with {Text = $"{notification.Text}\n\n{T($"🕒 {Time(notification.Time)}, delivered late")}"} : notification;
                if (await SendAsync(message, stoppingToken, isRepeat) != NotificationDeliveryStatus.Unreachable)
                    break;

                if (timeProvider.GetElapsedTime(since) > RetryFor)
                {
                    logger.LogError("Notification not delivered in {Time}, dropped: {Text}", RetryFor, notification.Text);
                    break;
                }

                await Task.Delay(delay, timeProvider, stoppingToken);
                delay = delay * 2 < maxRetryDelay ? delay * 2 : maxRetryDelay;
            }
        }
    }

    private async Task<NotificationDeliveryStatus> SendAsync(Notification notification, CancellationToken stoppingToken, bool isRepeat = false)
    {
        NotificationDelivery delivery;
        try
        {
            delivery = await channel.SendAsync(notification, stoppingToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            delivery = new NotificationDelivery(NotificationDeliveryStatus.Rejected, e);
        }

        stoppingToken.ThrowIfCancellationRequested();

        // A channel that is down goes on for hours: without the stack, and a warning only once for what must get through.
        if (delivery.Status == NotificationDeliveryStatus.Rejected)
            logger.LogError(delivery.Error, "Notification rejected: {Text}", notification.Text);
        else if (delivery.Status == NotificationDeliveryStatus.Unreachable)
            logger.Log(notification.IsImportant && !isRepeat ? LogLevel.Warning : LogLevel.Debug, "Notification not sent ({Error}): {Text}", delivery.Error?.Message, notification.Text);

        return delivery.Status;
    }

    private string Time(DateTimeOffset time)
    {
        var local = clock.ToLocal(time);
        return local.ToString(clock.DateOf(time) == clock.Today ? "HH:mm" : "dd.MM HH:mm", CultureInfo.InvariantCulture);
    }
}
