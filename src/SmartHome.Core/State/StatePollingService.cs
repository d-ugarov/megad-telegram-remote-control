using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartHome.Core.Configuration;
using SmartHome.Core.Devices;
using SmartHome.Core.Home;

namespace SmartHome.Core.State;

/// <summary> Keeps <see cref="HomeState"/> close to the devices: changes made by the controllers themselves (scenarios, schedules) are not always reported. </summary>
internal sealed class StatePollingService(
    HomeModel home,
    IDeviceGateway gateway,
    HomeState state,
    DeviceAvailability availability,
    TimeProvider timeProvider,
    IOptions<HomeOptions> options,
    ILogger<StatePollingService> logger) : BackgroundService
{
    /// <summary> How often a device that is down is read, also when the polling is off: until it is found back, presses that need it do nothing. </summary>
    private static readonly TimeSpan recoveryInterval = TimeSpan.FromSeconds(3);

    /// <summary> Without a line for this long nobody could tell a quiet night from a hung server. </summary>
    private static readonly TimeSpan aliveInterval = TimeSpan.FromHours(1);

    // A failure of either stops the server, as of any background service, and systemd starts it again.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) => await await Task.WhenAny(PollAsync(stoppingToken), RecoverAsync(stoppingToken));

    private async Task PollAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.StatePollInterval;
        if (interval == TimeSpan.Zero)
        {
            logger.LogInformation("State polling is off");
            state.CompleteFirstReading();
            return;
        }

        using var timer = new PeriodicTimer(interval, timeProvider);
        var toldAt = timeProvider.GetTimestamp();

        do
        {
            await state.ReadAsync(gateway, home.Entities, stoppingToken);
            state.CompleteFirstReading();

            if (timeProvider.GetElapsedTime(toldAt) >= aliveInterval)
            {
                toldAt = timeProvider.GetTimestamp();
                logger.LogInformation("Alive, the devices are read; memory: {Memory} MB", Environment.WorkingSet / 1_000_000);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RecoverAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(recoveryInterval, timeProvider);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var device in home.Entities.GroupBy(gateway.DeviceOf).Where(x => x.Key != null && availability.IsDown(x.Key)))
                await state.ReadAsync(gateway, device.ToList(), stoppingToken);
        }
    }
}
