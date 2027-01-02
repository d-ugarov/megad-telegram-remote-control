namespace SmartHome.Core.Notifications;

/// <summary>
/// A wet leak sensor closes its contact again and again - eight times in eight seconds on the shower sensor (checked
/// 2026-10-11) - and every closure is a request of the controller. The first notification of a sensor goes at once; the
/// next ones within <see cref="Window"/> are only counted, and the count goes as one line at its end. While the sensor
/// goes on, that is a line a minute; a window without repeats closes, and the next closure is sent at once again.
/// </summary>
internal sealed class NotificationBursts(NotificationQueue queue, TimeProvider timeProvider)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock sync = new();
    private readonly Dictionary<string, int> repeats = [];

    /// <param name="summary"> The line for the repeats of the window, by their count; null - not sent. </param>
    /// <returns> True - the first of a burst: send it now. </returns>
    public bool Start(string key, Func<int, Notification?> summary)
    {
        lock (sync)
        {
            if (repeats.TryGetValue(key, out var count))
            {
                repeats[key] = count + 1;
                return false;
            }

            repeats[key] = 0;
        }

        _ = SummarizeAsync(key, summary);
        return true;
    }

    private async Task SummarizeAsync(string key, Func<int, Notification?> summary)
    {
        while (true)
        {
            await Task.Delay(Window, timeProvider);

            int count;
            lock (sync)
            {
                count = repeats[key];
                if (count == 0)
                {
                    repeats.Remove(key);
                    return;
                }

                repeats[key] = 0;
            }

            if (summary(count) is { } line)
                queue.Enqueue(line);
        }
    }
}
