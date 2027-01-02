using Microsoft.Extensions.Logging;
using SmartHome.Core.Common;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Integrations.MegaD;

internal sealed class MegaDGateway(MegaDBindings bindings, MegaDClient client, DeviceAvailability availability, ILogger<MegaDGateway> logger) : IDeviceGateway
{
    /// <summary> <c>cnt</c> of an input: 0..65535, round. </summary>
    public const int CounterModulus = 65536;

    /// <summary>
    /// Meter inputs are in the P&amp;R mode: the counter steps on the closing and on the opening of the contact (the request log,
    /// 2026-10-11: closing - odd <c>cnt</c>, opening - the next, even one).
    /// </summary>
    private const int CountsPerPulse = 2;

    public async Task<IReadOnlyDictionary<string, EntityValue>> ReadAsync(IReadOnlyCollection<Entity> entities, CancellationToken cancellationToken,
                                                                              bool skipUnavailable = false)
    {
        var result = new Dictionary<string, EntityValue>();

        // One cmd=all per controller, in the order the controllers first appear.
        foreach (var group in entities.Select(x => (Entity: x, Controller: bindings.ControllerOf(x)))
                                      .Where(x => x.Controller != null)
                                      .GroupBy(x => x.Controller!))
        {
            if (skipUnavailable && availability.IsDown(bindings.InfoOf(group.Key)))
                continue;

            if (await TryReadAllAsync(group.Key, cancellationToken) is not { } ports)
                continue;

            foreach (var (entity, _) in group)
            {
                if (Parse(entity, ports) is { } value)
                    result[entity.Id] = value;
            }
        }

        return result;
    }

    /// <returns> Null - the controller did not answer: logged and reported by <see cref="DeviceAvailability"/>. </returns>
    private async Task<string[]?> TryReadAllAsync(MegaDController controller, CancellationToken cancellationToken)
    {
        try
        {
            string[]? ports = null;
            await AskAsync(controller, async () => ports = await client.ReadAllAsync(controller, bindings.PortCountOf(controller), cancellationToken), cancellationToken);
            return ports;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task AskAsync(MegaDController controller, Func<Task> request, CancellationToken cancellationToken)
    {
        try
        {
            await request();
            availability.Answered(bindings.InfoOf(controller));
        }
        catch (Exception e)
        {
            // Given up by the caller (a stop of the server): says nothing about the controller.
            if (!cancellationToken.IsCancellationRequested)
                availability.Failed(bindings.InfoOf(controller), e);
            throw;
        }
    }

    public Task<OperationResult> SwitchAsync(Entity entity, SwitchCommand command, CancellationToken cancellationToken)
    {
        if (entity.Type != EntityType.Switch || bindings.FindPort(entity) is not { } binding)
            return Task.FromResult(OperationResult.Failed($"{entity.Id} is not a MegaD relay"));

        var value = command switch
        {
            SwitchCommand.Off => 0,
            SwitchCommand.On => 1,
            SwitchCommand.Toggle => 2,
            _ => throw new NotSupportedException($"Command {command}"),
        };

        // "Everything off" is a dozen commands: the ones for a controller without power must not hold up the others.
        if (availability.IsDown(bindings.InfoOf(binding.Controller)))
            return Task.FromResult(OperationResult.Failed(T($"{binding.Controller.Name} does not answer")));

        return InvokeOperations.InvokeAsync(logger, $"{binding.Controller.Name} {binding.Port}:{value} ({entity.Id})",
                                            () => AskAsync(binding.Controller, () => client.SetAsync(binding.Controller, binding.Port, value, cancellationToken), cancellationToken));
    }

    public Task<OperationResult> RunValveAsync(Entity valve, ValveCommand command, CancellationToken cancellationToken)
    {
        if (bindings.FindValve(valve) is not { } binding)
            return Task.FromResult(OperationResult.Failed($"{valve.Id} is not a MegaD valve"));

        var input = binding.InputOf(command);
        return InvokeOperations.InvokeAsync(logger, $"{binding.Controller.Name} pt={input}&cmd=d ({valve.Id} {command})",
                                            () => AskAsync(binding.Controller, () => client.RunScenarioAsync(binding.Controller, input, cancellationToken), cancellationToken));
    }

    public Entity? LeakSensorOf(Entity valve) => bindings.LeakSensorOf(valve);

    public DeviceInfo? DeviceOf(Entity entity) => bindings.ControllerOf(entity) is { } controller ? bindings.InfoOf(controller) : null;

    public IReadOnlyList<Entity> ValvesOnTheDeviceOf(Entity valve) =>
        bindings.ControllerOf(valve) is { } controller ? bindings.EntitiesOf(controller).Where(x => x.Type == EntityType.Valve).ToList() : [valve];

    public PulseCounter? CounterOf(Entity meter) =>
        meter.Type == EntityType.Meter && bindings.FindPort(meter) != null ? new PulseCounter(CounterModulus, CountsPerPulse) : null;

    private EntityValue? Parse(Entity entity, string[] ports)
    {
        if (bindings.FindValve(entity) is { } valve)
        {
            return (ParseOnOff(ports, valve.OpenRelay), ParseOnOff(ports, valve.CloseRelay)) switch
            {
                (OnOff.On, _) => new ValveValue(ValveActivity.Opening),
                (_, OnOff.On) => new ValveValue(ValveActivity.Closing),
                (OnOff.Off, OnOff.Off) => new ValveValue(ValveActivity.Idle),
                _ => null,
            };
        }

        if (bindings.FindPort(entity) is not { } port)
            return null;

        if (entity.Type == EntityType.Meter)
            return ParseCounter(ports, port.Port) is { } count ? new CounterValue(count) : null;

        return ParseOnOff(ports, port.Port) is { } state ? new OnOffValue(state) : null;
    }

    /// <summary> <c>ON</c>, <c>OFF</c>; an input may carry its press counter: <c>OFF/12</c>. </summary>
    internal static OnOff? ParseOnOff(string[] ports, int port)
    {
        if (port >= ports.Length)
            return null;

        return ports[port].Split('/')[0].Trim().ToUpperInvariant() switch
        {
            "ON" => OnOff.On,
            "OFF" => OnOff.Off,
            _ => null,
        };
    }

    /// <summary> The counter of an input: <c>OFF/12</c> → 12. </summary>
    internal static int? ParseCounter(string[] ports, int port) =>
        port < ports.Length && ports[port].Split('/') is [_, var count] && int.TryParse(count.Trim(), out var value) && value is >= 0 and < CounterModulus
            ? value
            : null;
}
