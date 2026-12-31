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

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(PollAsync(stoppingToken), RecoverAsync(stoppingToken));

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

        do
        {
            await state.ReadAsync(gateway, home.Entities, stoppingToken);
            state.CompleteFirstReading();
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
