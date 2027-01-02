using Microsoft.Extensions.Logging;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using SmartHome.Core.Home;
using SmartHome.Core.Rules;
using SmartHome.Core.State;
using SmartHome.Core.Valves;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Menu;

/// <summary>
/// The menu of the house as in <c>master</c>: a page shows sub-pages, then its items with the state read from the
/// devices right now, then the dynamic list; a press on a switch switches it and draws the page again.
/// New: a button of a switch sets the state opposite to the one it showed, whatever the switch is now; a valve button opens or
/// closes the valve after a confirmation; the pages of automations and schedules and the cleaning of bathrooms, the pages of the
/// meters, of the clients of the router and of notifications, when they are on.
/// </summary>
public sealed class MenuService(
    HomeModel home,
    IDeviceGateway gateway,
    HomeState state,
    ValveService valves,
    AutomationMenu automations,
    ScheduleMenu schedules,
    CleaningMenu cleaning,
    CleaningService cleanings,
    NotificationMenu notifications,
    MeterMenu meters,
    NetworkMenu network,
    LeakWatch leaks,
    TimeProvider timeProvider,
    ILogger<MenuService> logger)
{
    /// <summary> A "yes" older than this asks again: a message left in the chat must not open the water a day later. </summary>
    public static readonly TimeSpan ConfirmationLifetime = TimeSpan.FromMinutes(2);

    public async Task<MenuPage> HandleAsync(MenuAction action, CancellationToken cancellationToken)
    {
        switch (action)
        {
            case MenuAction.OpenPage x when home.FindPage(x.PageId) is { } page:
                return await RenderAsync(page, cancellationToken);

            case MenuAction.Switch x when home.FindPage(x.PageId) is { } page && FindSwitch(page, x.EntityId) is { } entity:
                if (entity.ConfirmOff && x.Command != SwitchCommand.On && !IsConfirmed(x.Confirmed))
                    return AskSwitch(page, entity, x.Command);

                var problem = await SwitchAsync(entity, x.Command, cancellationToken);
                return await RenderAsync(page, cancellationToken, problem);

            case MenuAction.AskValve x when home.FindPage(x.PageId) is { } page && FindValveItem(page, x.EntityId, x.Command) is { } item:
                return await AskValveAsync(page, item, cancellationToken);

            case MenuAction.RunValve x when home.FindPage(x.PageId) is { } page && FindValveItem(page, x.EntityId, x.Command) is { } item:
                if (!IsConfirmed(x.Asked))
                    return await AskValveAsync(page, item, cancellationToken);

                // The sensor may have got wet since the question.
                if (x.Command == ValveCommand.Open && !x.Warned && await IsSensorWetAsync(item.Entity, cancellationToken))
                    return await AskValveAsync(page, item, cancellationToken);

                if (await valves.RunAsync(item.Entity, x.Command, cancellationToken) is CommandOutcome.Sent {Result.IsSuccess: true} && x.Warned)
                    cleanings.DropCheck(item.Entity);
                return await RenderAsync(page, cancellationToken);

            case MenuAction.Cleaning x when cleaning.IsAvailable && home.FindPage(x.PageId) is { } page && FindCleaningItem(page, x.EntityId) is { } item:
                return cleaning.Render(page, item);

            case MenuAction.ChangeCleaning x when cleaning.IsAvailable && home.FindPage(x.PageId) is { } page && FindCleaningItem(page, x.EntityId) is { } item:
                return cleaning.Change(page, item, x.Change);

            case MenuAction.Automations when automations.IsAvailable:
                return automations.Render();

            case MenuAction.SwitchAutomation x when automations.IsAvailable:
                return await automations.SwitchAsync(x.AutomationId, x.IsOn, cancellationToken);

            case MenuAction.Schedules when schedules.IsAvailable:
                return schedules.Render();

            case MenuAction.SwitchSchedule x when schedules.IsAvailable:
                return await schedules.SwitchAsync(x.AutomationId, x.IsOn, cancellationToken);

            case MenuAction.OpenRun x when schedules.IsAvailable:
                return schedules.RenderRun(x.AutomationId, x.RuleIndex);

            case MenuAction.ChangeRun x when schedules.IsAvailable:
                return await schedules.ChangeRunAsync(x, cancellationToken);

            case MenuAction.Vacation when schedules.IsAvailable:
                return schedules.RenderVacation();

            case MenuAction.ChangeVacation x when schedules.IsAvailable:
                return await schedules.ChangeVacationAsync(x.Change, cancellationToken);

            case MenuAction.Notifications when notifications.IsAvailable:
                return notifications.Render();

            case MenuAction.ChangeNotifications x when notifications.IsAvailable:
                return await notifications.ChangeAsync(x.Category, x.Mode);

            case MenuAction.Meters x when meters.IsAvailable:
                return await meters.RenderAllAsync(x.Period, cancellationToken);

            case MenuAction.Meter x when meters.IsAvailable && meters.FindMeter(x.EntityId) is { } meter:
                return await meters.RenderMeterAsync(meter, x.Year, cancellationToken);

            case MenuAction.MeterInput x when meters.IsAvailable && meters.FindMeter(x.EntityId) is { } meter:
                return meters.RenderInput(meter, x.Opened, x.Digits);

            case MenuAction.SaveMeter x when meters.IsAvailable && meters.FindMeter(x.EntityId) is { } meter:
                return await meters.SaveAsync(meter, x.Opened, x.Digits, cancellationToken);

            case MenuAction.Network x when network.IsAvailable:
                return await network.RenderAsync(x.Connected, cancellationToken);

            case MenuAction.NetworkHost x when network.IsAvailable:
                return await network.RenderHostAsync(x.Mac, cancellationToken);

            case MenuAction.SetNetworkPolicy x when network.IsAvailable:
                return await network.SetPolicyAsync(x.Mac, x.Policy, cancellationToken);

            default:
                return Dashboard();
        }
    }

    private MenuPage Dashboard()
    {
        var buttons = home.Dashboard.Select(x => new MenuButton(x.Title, new MenuAction.OpenPage(x.Id))).ToList();
        if (automations.IsAvailable)
            buttons.Add(new MenuButton(MenuTexts.AutomationsButton, new MenuAction.Automations()));
        if (schedules.IsAvailable)
            buttons.Add(new MenuButton(MenuTexts.SchedulesButton, new MenuAction.Schedules()));
        if (meters.IsAvailable)
            buttons.Add(new MenuButton(MenuTexts.MetersButton, new MenuAction.Meters(MeterPeriod.ThisMonth)));
        if (network.IsAvailable)
            buttons.Add(new MenuButton(MenuTexts.NetworkButton, new MenuAction.Network(Connected: true)));
        if (notifications.IsAvailable)
            buttons.Add(new MenuButton(MenuTexts.NotificationsButton, new MenuAction.Notifications()));

        return new MenuPage(MenuTexts.Dashboard, [], buttons, []);
    }

    /// <param name="problem"> Why the last press has done nothing. </param>
    private async Task<MenuPage> RenderAsync(MenuPageNode page, CancellationToken cancellationToken, string? problem = null)
    {
        var buttons = page.Pages.Select(x => new MenuButton(x.Title + MenuTexts.SubPageMark, new MenuAction.OpenPage(x.Id))).ToList();

        var toRead = page.Items.Select(x => x.Entity)
                         .Concat(page.ListSwitches != null ? home.Switches : [])
                         .Distinct()
                         .ToList();

        var snapshot = await state.ReadAsync(gateway, toRead, cancellationToken, skipUnavailable: true);

        buttons.AddRange(page.Items.Where(x => !x.Cleaning || cleaning.IsAvailable).Select(x => ItemButton(page, x, snapshot.GetValueOrDefault(x.Entity.Id))));

        if (page.ListSwitches is { } listed)
        {
            buttons.AddRange(home.Switches.Where(x => snapshot.GetValueOrDefault(x.Id) is OnOffValue value && value.State == listed)
                                 .Select(x => new MenuButton($"{StateText(x, listed)} {x.Name}", new MenuAction.Switch(page.Id, x.Id, Opposite(listed)))));
        }

        var footer = new List<MenuButton>();
        if (page.Parent != null)
            footer.Add(new MenuButton(MenuTexts.BackButton, new MenuAction.OpenPage(page.Parent.Id)));
        footer.Add(new MenuButton(MenuTexts.DashboardButton, new MenuAction.Dashboard()));

        List<string> text = problem == null ? [] : [problem];
        // Without it a switch loses its icon and "now on" loses its lines, and nobody knows why.
        text.AddRange(toRead.Where(x => !snapshot.ContainsKey(x.Id)).Select(x => gateway.DeviceOf(x)?.Name).OfType<string>().Distinct()
                            .Select(x => T($"⚠️ {x} does not answer: the state of its devices is not known.")));

        return new MenuPage(page.Title, text, buttons, footer);
    }

    private MenuButton ItemButton(MenuPageNode page, MenuItem item, EntityValue? value)
    {
        switch (item.Entity.Type)
        {
            case EntityType.Valve when item.Cleaning:
                return new MenuButton(cleaning.ButtonText(item), new MenuAction.Cleaning(page.Id, item.Entity.Id));
            case EntityType.Valve:
            {
                var running = valves.ActivityOf(item.Entity, value) == (item.Valve == ValveCommand.Open ? ValveActivity.Opening : ValveActivity.Closing);
                return new MenuButton(running ? $"{MenuTexts.PulseRunning} {item.Text}" : item.Text,
                                      new MenuAction.AskValve(page.Id, item.Entity.Id, item.Valve!.Value));
            }
            case EntityType.Switch:
                return new MenuButton(WithState(item, value),
                                      new MenuAction.Switch(page.Id, item.Entity.Id, value is OnOffValue known ? Opposite(known.State) : SwitchCommand.Toggle));
            default:
                // Inputs are only shown: the button draws the page again.
                return new MenuButton(WithState(item, value), new MenuAction.OpenPage(page.Id));
        }
    }

    private async Task<MenuPage> AskValveAsync(MenuPageNode page, MenuItem item, CancellationToken cancellationToken)
    {
        var read = await gateway.ReadAsync([item.Entity], cancellationToken);
        if (valves.ActivityOf(item.Entity, read.GetValueOrDefault(item.Entity.Id)) != ValveActivity.Idle)
            return await RenderAsync(page, cancellationToken);

        List<string> text = [$"{item.Text}?"];
        var isWet = item.Valve == ValveCommand.Open && await IsSensorWetAsync(item.Entity, cancellationToken);
        if (isWet)
            text.Insert(0, MenuTexts.SensorWet);

        return Question(page, item.Entity, text, new MenuAction.RunValve(page.Id, item.Entity.Id, item.Valve!.Value, timeProvider.GetUtcNow(), isWet));
    }

    /// <summary> The sensor fires when it gets wet, not while it is: over a wet one the water would run with no protection. </summary>
    private async Task<bool> IsSensorWetAsync(Entity valve, CancellationToken cancellationToken) =>
        gateway.LeakSensorOf(valve) is { } sensor &&
        (leaks.WasWetLately(sensor) || (await gateway.ReadAsync([sensor], cancellationToken)).GetValueOrDefault(sensor.Id) is OnOffValue {State: OnOff.On});

    private MenuPage AskSwitch(MenuPageNode page, Entity entity, SwitchCommand command) =>
        Question(page, entity, [command == SwitchCommand.Off ? T($"Turn off?") : T($"Its state is not known. Switch over?")],
                 new MenuAction.Switch(page.Id, entity.Id, command, timeProvider.GetUtcNow()));

    private static MenuPage Question(MenuPageNode page, Entity entity, IReadOnlyList<string> text, MenuAction yes) =>
        new(entity.Name, text, [], [new MenuButton(MenuTexts.Yes, yes), new MenuButton(MenuTexts.No, new MenuAction.OpenPage(page.Id))]);

    private bool IsConfirmed(DateTimeOffset? asked) => asked is { } time && (timeProvider.GetUtcNow() - time).Duration() <= ConfirmationLifetime;

    /// <returns> What went wrong; null - done. </returns>
    private async Task<string?> SwitchAsync(Entity entity, SwitchCommand command, CancellationToken cancellationToken)
    {
        var result = await gateway.SwitchAsync(entity, command, cancellationToken);
        logger.LogInformation("Menu: {Command} {Entity}: {Result}", command, entity.Id, result.Report());

        if (result.IsSuccess && InputRuleEngine.Expected((state.Get(entity.Id)?.Value as OnOffValue)?.State, command) is { } expected)
            state.Set(entity.Id, new OnOffValue(expected), StateSource.Menu);

        return result.IsSuccess ? null : T($"⚠️ {entity.Name} not switched: {result.Error}");
    }

    private static SwitchCommand Opposite(OnOff state) => state == OnOff.On ? SwitchCommand.Off : SwitchCommand.On;

    private Entity? FindSwitch(MenuPageNode page, string entityId)
    {
        var entity = home.FindEntity(entityId);
        if (entity?.Type != EntityType.Switch)
            return null;

        return page.Items.Any(x => x.Entity == entity) || page.ListSwitches != null ? entity : null;
    }

    private static MenuItem? FindValveItem(MenuPageNode page, string entityId, ValveCommand command) =>
        page.Items.FirstOrDefault(x => x.Entity.Id == entityId && x.Entity.Type == EntityType.Valve && x.Valve == command);

    private static MenuItem? FindCleaningItem(MenuPageNode page, string entityId) =>
        page.Items.FirstOrDefault(x => x.Entity.Id == entityId && x.Cleaning);

    private static string WithState(MenuItem item, EntityValue? value) =>
        value is OnOffValue known ? $"{StateText(item.Entity, known.State)} {item.Text}" : item.Text;

    private static string StateText(Entity entity, OnOff state) => entity.Icons?.For(state) ?? $"[{state}]";
}
