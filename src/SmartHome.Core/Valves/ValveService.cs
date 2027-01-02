using Microsoft.Extensions.Logging;
using SmartHome.Core.Common;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using System.Collections.Concurrent;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Valves;

/// <summary>
/// Water valves are driven by a scenario of the controller (one 25 s pulse on one line). The controller runs one
/// scenario with pauses at a time, so a valve gets no new command while a pulse is running on any valve of the same controller:
/// neither while the relays are on, nor between the command and the start of the pulse.
/// </summary>
public sealed class ValveService(IDeviceGateway gateway, HomeEventBus events, TimeProvider timeProvider, ILogger<ValveService> logger)
{
    /// <summary> A command is taken for running this long when the controller does not report the end of its pulse (25 s). </summary>
    public static readonly TimeSpan PulseTimeout = TimeSpan.FromSeconds(40);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new();
    private readonly ConcurrentDictionary<string, Pulse> pulses = new();

    /// <summary> The pulse as seen on the relays, or the command just sent if the pulse has not shown up yet. </summary>
    public ValveActivity ActivityOf(Entity valve, EntityValue? read)
    {
        if (read is ValveValue {Activity: not ValveActivity.Idle} value)
            return value.Activity;

        return pulses.TryGetValue(valve.Id, out var pulse) && timeProvider.GetElapsedTime(pulse.SentAt) < PulseTimeout
            ? ActivityOf(pulse.Command)
            : ValveActivity.Idle;
    }

    /// <param name="isRepeat"> Sent again after a failure: one more failure is not reported to the owner. </param>
    public async Task<CommandOutcome> RunAsync(Entity valve, ValveCommand command, CancellationToken cancellationToken, bool isRepeat = false)
    {
        var sync = locks.GetOrAdd(gateway.DeviceOf(valve)?.Id ?? valve.Id, _ => new SemaphoreSlim(1, 1));
        await sync.WaitAsync(cancellationToken);

        try
        {
            var outcome = await RunLockedAsync(valve, command, cancellationToken);
            logger.LogInformation("Valve {Valve} {Command}: {Outcome}", valve.Id, command, outcome);
            if (!isRepeat || outcome is CommandOutcome.Sent {Result.IsSuccess: true})
                events.Publish(new ValveCommandExecuted(valve, command, outcome));
            return outcome;
        }
        finally
        {
            sync.Release();
        }
    }

    /// <summary> The relay of the command went off: the pulse is over. </summary>
    public void OnPulseFinished(Entity valve, ValveCommand command)
    {
        if (pulses.TryGetValue(valve.Id, out var pulse) && pulse.Command == command)
            pulses.TryRemove(valve.Id, out _);
    }

    private async Task<CommandOutcome> RunLockedAsync(Entity valve, ValveCommand command, CancellationToken cancellationToken)
    {
        var sameDevice = gateway.ValvesOnTheDeviceOf(valve);
        var read = await gateway.ReadAsync(sameDevice, cancellationToken);
        if (sameDevice.Any(x => !read.ContainsKey(x.Id)))
            return new CommandOutcome.Sent(OperationResult.Failed(T($"the state of the valve relays could not be read")));

        if (sameDevice.Any(x => ActivityOf(x, read[x.Id]) != ValveActivity.Idle))
            return new CommandOutcome.Busy(read[valve.Id] is ValveValue relays && relays.Activity == ActivityOf(command));

        // Known before the answer: the controller may report the pulse sooner than it answers.
        var pulse = pulses[valve.Id] = new Pulse(command, timeProvider.GetTimestamp());
        var result = await gateway.RunValveAsync(valve, command, cancellationToken);

        // A failed command does not block the next one: the relays are read before it anyway.
        if (!result.IsSuccess)
            pulses.TryRemove(KeyValuePair.Create(valve.Id, pulse));

        return new CommandOutcome.Sent(result);
    }

    private static ValveActivity ActivityOf(ValveCommand command) => command == ValveCommand.Open ? ValveActivity.Opening : ValveActivity.Closing;

    /// <param name="SentAt"> <see cref="TimeProvider.GetTimestamp"/>: a corrected clock must not block the valves for hours. </param>
    private sealed record Pulse(ValveCommand Command, long SentAt);
}
