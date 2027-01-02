using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using SmartHome.Core.Home;
using System.Collections.Concurrent;

namespace SmartHome.Core.Valves;

/// <summary>
/// The controller reports a leak sensor when it gets wet, once. While the server is down nobody hears it: the valves are closed,
/// and the owner does not know why there is no water. So a sensor found wet by the polling, with nothing heard from it lately, is
/// reported as well (<see cref="LeakFound"/>).
/// </summary>
public sealed class LeakWatch(HomeModel home, IDeviceGateway gateway, CleaningService cleaning, HomeEventBus events, TimeProvider timeProvider) : IHomeEventHandler
{
    /// <summary> Within this time after a report the sensor is known to be wet: its contact flickers for hours. </summary>
    public static readonly TimeSpan SameLeak = TimeSpan.FromHours(1);

    /// <summary> A dry reading right after a wet one is a flicker of the contact. </summary>
    public static readonly TimeSpan Flicker = TimeSpan.FromMinutes(10);

    // By the monotonic clock.
    private readonly ConcurrentDictionary<string, long> reportedAt = new();
    private readonly ConcurrentDictionary<string, long> wetAt = new();

    public bool WasWetLately(Entity sensor) => IsWithin(wetAt, sensor, Flicker);

    public Task HandleAsync(HomeEvent homeEvent, CancellationToken cancellationToken)
    {
        switch (homeEvent)
        {
            case DeviceEventReceived {Kind: DeviceEventKind.LeakProtection, Entity: {Type: EntityType.Sensor} sensor}:
                Reported(sensor);
                break;

            case LeakHeldBack x:
                Reported(x.Sensor);
                break;

            case EntityStateChanged {Current.Value: OnOffValue {State: OnOff.On}} change when home.FindEntity(change.EntityId) is {Type: EntityType.Sensor} sensor:
                wetAt[sensor.Id] = timeProvider.GetTimestamp();
                if (ValveClosedBy(sensor) is { } valve && cleaning.UntilOf(valve) == null && !IsWithin(reportedAt, sensor, SameLeak))
                {
                    reportedAt[sensor.Id] = timeProvider.GetTimestamp();
                    events.Publish(new LeakFound(valve, sensor));
                }
                break;
        }

        return Task.CompletedTask;
    }

    private void Reported(Entity sensor) => reportedAt[sensor.Id] = wetAt[sensor.Id] = timeProvider.GetTimestamp();

    private Entity? ValveClosedBy(Entity sensor) => home.Entities.FirstOrDefault(x => x.Type == EntityType.Valve && gateway.LeakSensorOf(x) == sensor);

    private bool IsWithin(ConcurrentDictionary<string, long> times, Entity sensor, TimeSpan limit) =>
        times.TryGetValue(sensor.Id, out var time) && timeProvider.GetElapsedTime(time) < limit;
}
