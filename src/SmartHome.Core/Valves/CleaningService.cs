using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartHome.Core.Common;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using SmartHome.Core.Home;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Valves;

/// <summary>
/// Cleaning of a bathroom: for a while its leak sensor does not close the valves, so the floor can be washed.
/// <para>
/// The controller closes the valves by itself unless the server answers 200 to the sensor, so the server answers 200
/// only while the cleaning lasts: a server that is down, hung or unreachable leaves the protection on. The end is looked at on
/// every event, by the monotonic clock: neither a late timer nor a corrected clock holds the sensor back for longer. Nothing is
/// saved: a restart of the server ends the cleaning.
/// </para>
/// <para>
/// The sensor reports when it gets wet, not while it is wet. So whenever nobody may have acted on a wet one - after a cleaning, after
/// a start of the server or of the controller, which may have cut a pulse short - the server reads it and closes the valves.
/// </para>
/// </summary>
public sealed class CleaningService(
    HomeModel home,
    IDeviceGateway gateway,
    ValveService valves,
    HomeEventBus events,
    TimeProvider timeProvider,
    IOptions<CleaningSettings> settings,
    ILogger<CleaningService> logger) : IHostedService
{
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(2);

    /// <summary> The contact of a wet sensor flickers: a check reads it this many times, a second apart; one "on" is wet. </summary>
    public const int EndReads = 3;

    /// <summary> So many failures to close in a row (two minutes) - and somebody has to do it by hand. </summary>
    private const int FailuresToTell = 12;

    /// <summary> Shorter than a pulse (25 s): the one whose answer got lost is seen on the relay. </summary>
    private static readonly TimeSpan retryDelay = TimeSpan.FromSeconds(10);

    private readonly Lock sync = new();
    private readonly Dictionary<string, Cleaning> cleanings = [];
    private readonly Dictionary<string, CancellationTokenSource> checks = [];
    private readonly CancellationTokenSource stopping = new();

    public bool IsAvailable => settings.Value.Enabled;

    /// <summary> The end of the cleaning of this valve; null when there is none. </summary>
    public DateTimeOffset? UntilOf(Entity valve)
    {
        lock (sync)
            return cleanings.GetValueOrDefault(valve.Id) is { } cleaning && Remaining(cleaning) is var left && left > TimeSpan.Zero ? timeProvider.GetUtcNow() + left : null;
    }

    /// <summary> True - the leak sensor fired during the cleaning: the controller must not close the valve. </summary>
    public bool HoldsBack(Entity valve, Entity sensor)
    {
        if (!IsAvailable || UntilOf(valve) == null)
            return false;

        logger.LogWarning("Leak sensor {Sensor} held back: {Valve} is being cleaned", sensor.Id, valve.Id);
        events.Publish(new LeakHeldBack(valve, sensor));
        return true;
    }

    /// <summary> Starts the cleaning or moves its end: <paramref name="duration"/> from now. </summary>
    public void StartCleaning(Entity valve, TimeSpan duration)
    {
        if (!IsAvailable || gateway.LeakSensorOf(valve) == null)
            throw new InvalidOperationException($"{valve.Id} cannot be cleaned");

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(duration, MaxDuration);

        var cleaning = new Cleaning(timeProvider.GetTimestamp(), duration);
        lock (sync)
        {
            // The check of the previous cleaning gives way: the new one ends with a check as well.
            StopCheck(valve);
            Remove(valve);
            cleanings[valve.Id] = cleaning;

            // Not on the thread of the timer.
            cleaning.Timer = timeProvider.CreateTimer(_ => Task.Run(() => End(valve, cleaning)), null, duration, Timeout.InfiniteTimeSpan);
        }

        var until = timeProvider.GetUtcNow() + duration;
        logger.LogInformation("Cleaning of {Valve} until {Until:O}", valve.Id, until);
        events.Publish(new CleaningStarted(valve, until));
    }

    /// <summary>
    /// When this returns, the leak sensor closes the valves again. The sensor is checked in the background: the bot is not held up
    /// while the valves are being closed.
    /// </summary>
    public void EndCleaning(Entity valve) => End(valve, expected: null);

    /// <summary>
    /// A person has opened the water, warned about the wet sensor: what is left of the check must not close it again behind their back.
    /// </summary>
    public void DropCheck(Entity valve)
    {
        lock (sync)
            StopCheck(valve);
    }

    /// <summary> The server or the controller of the valve has started: nobody may have closed the valve over a wet sensor. </summary>
    public void CheckAfterStart(Entity valve)
    {
        if (!IsAvailable || gateway.LeakSensorOf(valve) == null)
            return;

        lock (sync)
        {
            // A cleaning ends with a check, and a check that is running goes on.
            if (!cleanings.ContainsKey(valve.Id) && !checks.ContainsKey(valve.Id))
                StartCheck(valve, wasCleaned: false);
        }
    }

    Task IHostedService.StartAsync(CancellationToken cancellationToken)
    {
        foreach (var valve in home.Entities.Where(x => x.Type == EntityType.Valve))
            CheckAfterStart(valve);

        return Task.CompletedTask;
    }

    Task IHostedService.StopAsync(CancellationToken cancellationToken)
    {
        stopping.Cancel();
        lock (sync)
        {
            foreach (var cleaning in cleanings.Values)
                cleaning.Timer?.Dispose();
        }

        return Task.CompletedTask;
    }

    private TimeSpan Remaining(Cleaning cleaning) => cleaning.Duration - timeProvider.GetElapsedTime(cleaning.StartedAt);

    /// <param name="expected"> The cleaning the timer was set for; null - ended from the menu. </param>
    private void End(Entity valve, Cleaning? expected)
    {
        lock (sync)
        {
            // Ended from the menu already, or moved: the timer of the new end does it.
            if (!cleanings.TryGetValue(valve.Id, out var cleaning) || expected != null && cleaning != expected)
                return;

            Remove(valve);
            StartCheck(valve, wasCleaned: true);
        }
    }

    /// <summary> Under <see cref="sync"/>. </summary>
    private void Remove(Entity valve)
    {
        if (cleanings.Remove(valve.Id, out var cleaning))
            cleaning.Timer?.Dispose();
    }

    /// <summary> Under <see cref="sync"/>. </summary>
    private void StartCheck(Entity valve, bool wasCleaned)
    {
        var check = checks[valve.Id] = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        _ = Task.Run(() => CheckAsync(valve, wasCleaned, check), CancellationToken.None);
    }

    /// <summary> Under <see cref="sync"/>. </summary>
    private void StopCheck(Entity valve)
    {
        // Asynchronously: what waits for the token must not go on under the lock.
        if (checks.Remove(valve.Id, out var check))
            _ = check.CancelAsync();
    }

    private async Task CheckAsync(Entity valve, bool wasCleaned, CancellationTokenSource check)
    {
        try
        {
            await CloseIfWetAsync(valve, wasCleaned, check.Token);
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested)
        {
            // A new cleaning, a person, or a stop of the server.
        }
        catch (Exception e)
        {
            logger.LogError(e, "The check of the leak sensor of {Valve} failed", valve.Id);
            events.Publish(new ServerProblem(T($"{valve.Name}: the leak sensor could not be checked, check it: {e.Message}")));
        }
        finally
        {
            lock (sync)
            {
                if (checks.GetValueOrDefault(valve.Id) == check)
                    checks.Remove(valve.Id);
            }
        }
    }

    /// <summary>
    /// Goes on until the sensor is known to be dry or the valve is closing: the controller may be out of reach (just after a power cut
    /// it starts together with the server), or still be running another pulse.
    /// </summary>
    /// <param name="wasCleaned"> False - checked just in case: only a wet sensor is worth a message. </param>
    private async Task CloseIfWetAsync(Entity valve, bool wasCleaned, CancellationToken cancellationToken)
    {
        var isWet = false;
        var failures = 0;

        for (var attempt = 1;; attempt++)
        {
            if (attempt > 1)
                await Task.Delay(retryDelay, timeProvider, cancellationToken);

            // Once wet, it is closed whatever the flickering contact says later.
            if (!isWet)
            {
                var sensor = await ReadSensorAsync(valve, cancellationToken);
                if (sensor != SensorCheck.NotRead || attempt == 1)
                    logger.LogInformation("Leak sensor of {Valve} checked: {Sensor}", valve.Id, sensor);

                if (sensor == SensorCheck.Wet || wasCleaned && (sensor == SensorCheck.Dry || attempt == 1))
                    events.Publish(new LeakSensorChecked(valve, sensor));
                if (sensor == SensorCheck.Dry)
                    return;
                if (sensor == SensorCheck.NotRead)
                    continue;
                isWet = true;
            }

            var outcome = await valves.RunAsync(valve, ValveCommand.Close, cancellationToken, isRepeat: failures > 0);
            if (outcome is CommandOutcome.Sent {Result.IsSuccess: true} or CommandOutcome.Busy {IsSame: true})
                return;

            if (++failures == FailuresToTell)
                events.Publish(new ValveNotClosed(valve, outcome is CommandOutcome.Sent sent ? sent.Result.Error! : T($"another pulse is running")));
        }
    }

    /// <summary> Dry - only when every read says so: one read of a flickering contact is not enough, and a failed one says nothing. </summary>
    private async Task<SensorCheck> ReadSensorAsync(Entity valve, CancellationToken cancellationToken)
    {
        var sensor = gateway.LeakSensorOf(valve)!;
        var dryReads = 0;
        for (var i = 0; i < EndReads; i++)
        {
            if (i > 0)
                await Task.Delay(TimeSpan.FromSeconds(1), timeProvider, cancellationToken);

            var read = await gateway.ReadAsync([sensor], cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            switch (read.GetValueOrDefault(sensor.Id))
            {
                case OnOffValue {State: OnOff.On}:
                    return SensorCheck.Wet;
                case OnOffValue:
                    dryReads++;
                    break;
            }
        }

        return dryReads == EndReads ? SensorCheck.Dry : SensorCheck.NotRead;
    }

    /// <param name="startedAt"> <see cref="TimeProvider.GetTimestamp"/>. </param>
    private sealed class Cleaning(long startedAt, TimeSpan duration)
    {
        public long StartedAt { get; } = startedAt;
        public TimeSpan Duration { get; } = duration;
        public ITimer? Timer { get; set; }
    }
}
