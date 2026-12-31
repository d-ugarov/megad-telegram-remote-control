using SmartHome.Core.Devices;
using SmartHome.Core.Events;
using SmartHome.Core.Meters;
using SmartHome.Core.Entities;
using SmartHome.Core.State;
using SmartHome.Core.Valves;

namespace SmartHome.Integrations.MegaD;

/// <summary>
/// After a restart the outputs of the controller are whatever its settings say: the state is read again. The light is
/// not restored, as in <c>master</c>. The counters of the inputs start from zero.
/// A pulse of a valve that was running is cut short, so the leak sensors are checked.
/// </summary>
internal sealed class MegaDRestartHandler(MegaDBindings bindings, IDeviceGateway gateway, HomeState state, MeterService meters, CleaningService cleaning) : IHomeEventHandler
{
    public async Task HandleAsync(HomeEvent homeEvent, CancellationToken cancellationToken)
    {
        if (homeEvent is not DeviceRestarted restarted ||
            bindings.Controllers.Values.FirstOrDefault(x => bindings.InfoOf(x).Id == restarted.DeviceId) is not { } controller)
            return;

        var entities = bindings.EntitiesOf(controller).ToList();
        state.Forget(entities.Select(x => x.Id));
        meters.CountersRestarted(entities);
        foreach (var valve in entities.Where(x => x.Type == EntityType.Valve))
            cleaning.CheckAfterStart(valve);

        await state.ReadAsync(gateway, entities, cancellationToken);
    }
}
