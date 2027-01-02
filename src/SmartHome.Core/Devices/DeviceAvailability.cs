using Microsoft.Extensions.Logging;
using SmartHome.Core.Events;

namespace SmartHome.Core.Devices;

/// <summary>
/// Whether the devices answer. An integration reports the outcome of every request; a device that has not answered for
/// <see cref="UnavailableAfter"/> is reported to the owner once, and once more when it is back. By time, not by the number of
/// failures: a few presses during a short drop of the network are not an outage. By the monotonic clock: the clock of the machine
/// may be corrected in the middle of an outage.
/// <para>
/// The log gets the first failure in full, then a line an hour: the devices are read every few seconds, and an outage must not
/// fill the log with the same error.
/// </para>
/// </summary>
public sealed class DeviceAvailability(HomeEventBus events, TimeProvider timeProvider, ILogger<DeviceAvailability> logger)
{
    public static readonly TimeSpan UnavailableAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// So many requests in a row without an answer - and nobody waits for the device any more. Not the first one: after a single
    /// lost request the rules would decide without the state of lights that are fine.
    /// </summary>
    public const int DownAfterFailures = 2;

    private static readonly TimeSpan logInterval = TimeSpan.FromHours(1);

    private readonly Lock sync = new();
    private readonly Dictionary<string, Outage> outages = [];

    /// <summary>
    /// Asked in the background only (<see cref="State.StatePollingService"/>), until it answers. A press must not wait two seconds for
    /// every request to a controller without power, one after another, while the light it is about is on a working one.
    /// </summary>
    public bool IsDown(DeviceInfo device)
    {
        lock (sync)
            return outages.TryGetValue(device.Id, out var outage) && outage.FailuresInRow >= DownAfterFailures;
    }

    /// <summary> A request of the device itself: it is up, though it may not have answered lately. </summary>
    public void Heard(DeviceInfo device)
    {
        lock (sync)
        {
            if (outages.TryGetValue(device.Id, out var outage))
                outage.FailuresInRow = 0;
        }
    }

    public void Answered(DeviceInfo device)
    {
        lock (sync)
        {
            if (!outages.Remove(device.Id, out var outage))
                return;

            var duration = timeProvider.GetElapsedTime(outage.Since);
            logger.LogInformation("{Device} answers again after {Duration}, failed requests: {Failures}", device.Name, duration, outage.Failures);

            if (outage.IsReported)
                events.Publish(new DeviceAvailable(device, duration));
        }
    }

    public void Failed(DeviceInfo device, Exception error)
    {
        lock (sync)
        {
            var now = timeProvider.GetTimestamp();

            if (!outages.TryGetValue(device.Id, out var outage))
            {
                outages[device.Id] = new Outage(now) {Failures = 1, FailuresInRow = 1, LoggedAt = now};
                logger.LogError(error, "{Device} does not answer: {Error}", device.Name, error.Message);
                return;
            }

            outage.Failures++;
            outage.FailuresInRow++;

            if (timeProvider.GetElapsedTime(outage.LoggedAt) >= logInterval)
            {
                outage.LoggedAt = now;
                logger.LogError("{Device} still does not answer, for {Duration}, failed requests: {Failures}: {Error}", device.Name,
                                timeProvider.GetElapsedTime(outage.Since), outage.Failures, error.Message);
            }

            if (outage.IsReported || timeProvider.GetElapsedTime(outage.Since) < UnavailableAfter)
                return;

            outage.IsReported = true;
            events.Publish(new DeviceUnavailable(device, error.Message));
        }
    }

    /// <param name="since"> <see cref="TimeProvider.GetTimestamp"/>, as the other times here. </param>
    private sealed class Outage(long since)
    {
        public long Since { get; } = since;
        public int Failures { get; set; }
        public int FailuresInRow { get; set; }
        public long LoggedAt { get; set; }
        public bool IsReported { get; set; }
    }
}

/// <param name="Id"> Unique among integrations, e.g. <c>megad:1</c>. </param>
/// <param name="GuardsLeaks"> The leak protection of some bathroom runs on this device. </param>
public sealed record DeviceInfo(string Id, string Name, bool GuardsLeaks);
