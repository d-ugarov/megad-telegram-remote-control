using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartHome.Core.Notifications;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Clients.Telegram;

internal sealed class TelegramNotificationChannel(TelegramBotClientProvider clientProvider, IOptions<TelegramOptions> options, ILogger<TelegramNotificationChannel> logger)
    : INotificationChannel
{
    private const int TooManyRequests = 429;
    private const int ServerErrors = 500;

    /// <summary>
    /// A topic per category when the chat is a group with topics; the rest goes to the general topic. A topic Telegram
    /// rejects (deleted or closed by the owner) does not lose the message: it goes to the general topic with a warning.
    /// </summary>
    public async Task<NotificationDelivery> SendAsync(Notification notification, CancellationToken cancellationToken)
    {
        if (options.Value.UseFakeBot || options.Value.NotificationChatId is not { } chatId)
        {
            logger.LogInformation("Notification (not sent): {Category}: {Text}", notification.Category, notification.Text);
            return NotificationDelivery.Delivered;
        }

        int? topic = options.Value.NotificationTopics.TryGetValue(notification.Category.ToString(), out var id) ? id : null;

        var delivery = await SendAsync(chatId, topic, notification.Text, notification, cancellationToken);
        if (delivery.Status != NotificationDeliveryStatus.Rejected || topic == null)
            return delivery;

        logger.LogWarning("Telegram rejected a notification for topic {Topic} of {Category}, sent to the general one: {Error}", topic, notification.Category, delivery.Error?.Message);

        return await SendAsync(chatId, null, $"{notification.Text}\n\n{T($"⚠️ Not delivered to the topic of {Word(notification.Category.ToString())} ({topic}): {delivery.Error?.Message}")}", notification,
                               cancellationToken);
    }

    private async Task<NotificationDelivery> SendAsync(long chatId, int? topic, string text, Notification notification, CancellationToken cancellationToken)
    {
        var keyboard = notification.Buttons.Count > 0 ? TelegramMenuRenderer.Keyboard(notification.Buttons) : null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Value.SendTimeout);

        try
        {
            await clientProvider.Client.SendMessage(chatId, text, replyMarkup: keyboard, messageThreadId: topic, disableNotification: notification.Silent,
                                                    cancellationToken: timeout.Token);
            return NotificationDelivery.Delivered;
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            return new NotificationDelivery(NotificationDeliveryStatus.Unreachable, new TimeoutException(T($"no answer in {options.Value.SendTimeout.TotalSeconds:0.#} s"), e));
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            return new NotificationDelivery(IsRejected(e) ? NotificationDeliveryStatus.Rejected : NotificationDeliveryStatus.Unreachable, e);
        }
    }

    /// <summary> Telegram answered and refused; its own trouble, too many requests and anything on the way to it pass with time. </summary>
    private static bool IsRejected(Exception error) => error is ApiRequestException {ErrorCode: not TooManyRequests and < ServerErrors};
}
