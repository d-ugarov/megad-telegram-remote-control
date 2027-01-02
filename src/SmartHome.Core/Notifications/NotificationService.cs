using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartHome.Core.Common;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using SmartHome.Core.Home;
using SmartHome.Core.Menu;
using System.Globalization;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Notifications;

/// <param name="Buttons"> Menu buttons under the text, one per row: the owner acts on the notification right away. </param>
/// <param name="Silent"> Delivered without a sound. </param>
/// <param name="Time"> When it happened. </param>
public sealed record Notification(string Text, NotificationCategory Category, IReadOnlyList<MenuButton> Buttons, bool Silent, DateTimeOffset Time)
{
    /// <summary> Sent again when the channel is down: the categories that cannot be turned down. </summary>
    public bool IsImportant => !NotificationPreferences.Adjustable.Contains(Category);
}

/// <summary>
/// The owner learns about every request of the controllers and every command of the rules, as in <c>master</c>, and
/// of the automations - each in its category, sent as the owner chose for it (<see cref="NotificationPreferences"/>).
/// Repeats of a leak sensor are counted, not sent one by one (<see cref="NotificationBursts"/>).
/// </summary>
internal sealed class NotificationService(NotificationQueue queue, NotificationBursts bursts, HomeModel home, HouseClock clock, NotificationPreferences preferences,
                                          IOptions<NotificationSettings> settings, ILogger<NotificationService> logger)
    : IHomeEventHandler
{
    public Task HandleAsync(HomeEvent homeEvent, CancellationToken cancellationToken)
    {
        if (Format(homeEvent) is not { } text)
            return Task.CompletedTask;

        // Also what is turned down or repeated: the log is the only place where all of it is.
        // A warning - also the end of a problem, so that both are found in one place.
        var isProblem = text.Contains('⚠') || text.StartsWith("🚨", StringComparison.Ordinal) || text.StartsWith('✅');
        logger.Log(isProblem ? LogLevel.Warning : LogLevel.Information, "{Category}: {Text}", Category(homeEvent), text);

        if (Burst(homeEvent) is var (key, repeats) && !bursts.Start(key, count => Create(homeEvent, repeats(count))))
            return Task.CompletedTask;

        if (Create(homeEvent, text) is { } notification)
            queue.Enqueue(notification);

        return Task.CompletedTask;
    }

    /// <summary> Null - the category is turned off. </summary>
    private Notification? Create(HomeEvent homeEvent, string text)
    {
        var category = Category(homeEvent);
        var mode = preferences.ModeOf(category);
        return mode == NotificationMode.Off ? null : new Notification(text, category, Buttons(homeEvent), Silent: mode == NotificationMode.Silent, clock.Now);
    }

    /// <summary> Events of a leak sensor: the key of its burst and the line for the repeats. </summary>
    private static (string Key, Func<int, string> Repeats)? Burst(HomeEvent homeEvent) => homeEvent switch
    {
        DeviceEventReceived {Kind: DeviceEventKind.LeakProtection, Entity: {Type: EntityType.Sensor} sensor} x =>
            ($"sensor:{sensor.Id}", count => T($"{x.Device}: {sensor.Name}: {count} more {Times(count)} in a minute")),
        LeakHeldBack x =>
            ($"held:{x.Sensor.Id}", count => T($"🚨 {x.Sensor.Name} fired {count} more {Times(count)} during the cleaning — {x.Valve.Name} not closed")),
        _ => null,
    };

    private static string Times(int count) => count == 1 ? T($"time") : T($"times");

    /// <summary> A command that failed is <see cref="NotificationCategory.System"/>: turning its category down does not hide it. </summary>
    internal static NotificationCategory Category(HomeEvent homeEvent) => homeEvent switch
    {
        DeviceEventReceived {Kind: DeviceEventKind.LeakProtection} => NotificationCategory.Security,
        DeviceEventReceived {Kind: DeviceEventKind.Unknown} => NotificationCategory.System,
        DeviceEventReceived {Kind: DeviceEventKind.Meter} => NotificationCategory.Meters,
        DeviceEventReceived => NotificationCategory.Events,
        ValveCommandExecuted or CleaningStarted or LeakHeldBack or LeakSensorChecked or ValveNotClosed or LeakFound => NotificationCategory.Security,
        RuleCommandExecuted {Outcome: CommandOutcome.Sent {Result.IsSuccess: false}} => NotificationCategory.System,
        RuleCommandExecuted => NotificationCategory.Events,
        AutomationCommandExecuted {Outcome: CommandOutcome.Sent {Result.IsSuccess: false}} => NotificationCategory.System,
        AutomationCommandExecuted => NotificationCategory.Automation,
        MeterReadingEntered => NotificationCategory.Meters,
        _ => NotificationCategory.System,
    };

    internal string? Format(HomeEvent homeEvent) => homeEvent switch
    {
        DeviceEventReceived x => $"{x.Device}: {x.Text}",
        DeviceRestarted x => T($"🔄 {x.Device} restarted"),
        RuleCommandExecuted x => T($"→ {x.Target.Name}: {Command(x.Command)} — {Outcome(x.Outcome)}"),
        ValveCommandExecuted x => $"💧 {x.Valve.Name}: {(x.Command == ValveCommand.Open ? T($"open") : T($"close"))} — {Outcome(x.Outcome)}",
        AutomationCommandExecuted x => T($"🤖 {x.Origin} → {x.Target.Name}: {Of(x.Command)} — {Outcome(x.Outcome)}"),
        ServerProblem x => $"⚠️ {x.Text}",
        CleaningStarted x => T($"🧽 {x.Valve.Name}: cleaning until {Time(x.Until)}, the leak sensor does not close the valves"),
        LeakHeldBack x => T($"🚨 {x.Sensor.Name} fired during the cleaning — {x.Valve.Name} not closed"),
        LeakSensorChecked {Sensor: SensorCheck.Dry} x => T($"🧽 {x.Valve.Name}: cleaning over, the leak sensor closes the valves again"),
        LeakSensorChecked {Sensor: SensorCheck.Wet} x => T($"🚨 {x.Valve.Name}: the leak sensor is wet — closing the valves"),
        LeakSensorChecked x => T($"⚠️ {x.Valve.Name}: cleaning over, the leak sensor could not be read — check it: a sensor still wet does not close the valves"),
        ValveNotClosed x => T($"🚨 {x.Valve.Name} is NOT closed, the leak sensor is wet: {x.Reason}. Close the water by hand; the server goes on trying"),
        LeakFound when !settings.Value.HealthEnabled => null,
        LeakFound x => T($"🚨 {x.Sensor.Name} is wet, and it has not been reported: the server, the controller or the network was down. Check the bathroom and {x.Valve.Name}"),
        AutomationGaveUp x => T($"⚠️ {x.Origin} → {x.Target.Name}: {Of(x.Command)} not done, given up after {Duration(x.Late)}: the controller did not answer"),
        StorageUnavailable x => T($"⚠️ The database does not save: {Word(x.Error)}. The server works from memory; what changes now is forgotten with a restart"),
        StorageAvailable x => T($"✅ The database saves again, after {Duration(x.Outage)}"),
        DelayedActionDropped x => T($"⚠️ {x.Origin}: {x.Action} not done, {Duration(x.Late)} late (the server was down)"),
        DeviceUnavailable or DeviceAvailable or ServerStarted when !settings.Value.HealthEnabled => null,
        DeviceUnavailable x => T($"⚠️ {x.Device.Name} does not answer: {Word(x.Error)}. Check its power and network") + (x.Device.GuardsLeaks ? T($" — the leak protection runs on it") : ""),
        DeviceAvailable x => T($"✅ {x.Device.Name} answers again, after {Duration(x.Outage)}"),
        ServerStarted {Crashes: > 0} x => T($"⚠️ Server started again, version {x.Version}: the previous run did not stop normally (a crash or a power cut)")
                                          + (x.Crashes > 1 ? T($", {x.Crashes} times since the last message") : ""),
        ServerStarted x => T($"🟢 Server started, version {x.Version}") + (x.Downtime is { } downtime ? T($", was down {Duration(downtime)}") : ""),
        MeterReadingEntered x => T($"✏️ {x.Meter.Name}: {Reading(x.Meter, x.Reading)} entered") + (x.Previous is { } previous ? T($", was {Reading(x.Meter, previous)}") : ""),
        _ => null,
    };

    /// <summary> A leak the controller has not dealt with: closing the valves is one press away (with the usual confirmation). </summary>
    private IReadOnlyList<MenuButton> Buttons(HomeEvent homeEvent)
    {
        var valve = homeEvent switch
        {
            LeakHeldBack x => x.Valve,
            LeakFound x => x.Valve,
            ValveNotClosed x => x.Valve,
            _ => null,
        };

        return valve != null && home.FindValveItem(valve, ValveCommand.Close) is var (page, item)
            ? [new MenuButton(item.Text, new MenuAction.AskValve(page.Id, valve.Id, ValveCommand.Close))]
            : [];
    }

    private string Time(DateTimeOffset time) => clock.ToLocal(time).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string Reading(Entity meter, decimal value) => $"{MeterMenu.Format(meter.Meter!, value)} {Word(meter.Meter!.Unit)}";

    private static string Command(SwitchCommand command) => command switch
    {
        SwitchCommand.On => T($"on"),
        SwitchCommand.Off => T($"off"),
        SwitchCommand.Toggle => T($"toggle"),
        _ => command.ToString(),
    };

    private static string Outcome(CommandOutcome outcome) => outcome switch
    {
        CommandOutcome.Sent {Result.IsSuccess: true} => T($"OK"),
        CommandOutcome.Sent x => T($"⚠️ failed: {Word(x.Result.Error!)}"),
        CommandOutcome.Skipped x => T($"skipped, already {Of(x.State)}"),
        CommandOutcome.Busy => T($"skipped, the previous pulse is still running"),
        CommandOutcome.Withheld {Reason: WithheldReason.Vacation} => T($"skipped, vacation"),
        CommandOutcome.Withheld {Reason: WithheldReason.SkippedOnce} => T($"skipped once from the menu"),
        _ => outcome.ToString(),
    };
}
