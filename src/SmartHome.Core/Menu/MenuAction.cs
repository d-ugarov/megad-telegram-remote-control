using SmartHome.Core.Automations;
using SmartHome.Core.Entities;
using SmartHome.Core.Notifications;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SmartHome.Core.Menu;

/// <summary>
/// What a menu button does. Serialized into a short string (Telegram callback data, 64 bytes at most) built from ids of
/// the config: buttons of old messages keep working while the config does not change; anything unknown opens the dashboard.
/// </summary>
public abstract partial record MenuAction
{
    public const int MaxLength = 64;

    private const char separator = ':';

    public sealed record Dashboard : MenuAction;

    public sealed record OpenPage(string PageId) : MenuAction;

    /// <param name="Command">
    /// What the button sets, by the state the page showed: a second press, or a press on an old message, does not do the opposite.
    /// <see cref="SwitchCommand.Toggle"/> - when the state was not known.
    /// </param>
    /// <param name="Confirmed"> When the question of <see cref="Entity.ConfirmOff"/> was asked; null - not asked. </param>
    public sealed record Switch(string PageId, string EntityId, SwitchCommand Command, DateTimeOffset? Confirmed = null) : MenuAction;

    /// <summary> First press of a valve button: asks for a confirmation. </summary>
    public sealed record AskValve(string PageId, string EntityId, ValveCommand Command) : MenuAction;

    /// <param name="Asked"> When the question was asked: an old "yes" asks again. </param>
    /// <param name="Warned"> The question said that the leak sensor is wet. </param>
    public sealed record RunValve(string PageId, string EntityId, ValveCommand Command, DateTimeOffset Asked, bool Warned = false) : MenuAction;

    /// <summary> The page of automations: on/off switches and what is scheduled. </summary>
    public sealed record Automations : MenuAction;

    public sealed record SwitchAutomation(string AutomationId, bool IsOn) : MenuAction;

    /// <summary> The page of schedules: their next runs, on/off switches and the vacation. </summary>
    public sealed record Schedules : MenuAction;

    public sealed record SwitchSchedule(string AutomationId, bool IsOn) : MenuAction;

    /// <summary> The page of the next run of a schedule rule. </summary>
    public sealed record OpenRun(string AutomationId, int RuleIndex) : MenuAction;

    /// <param name="RunTime"> The run the page showed: an old message does not change the run after it. </param>
    public sealed record ChangeRun(string AutomationId, int RuleIndex, DateTimeOffset RunTime, RunChange Change) : MenuAction;

    public sealed record Vacation : MenuAction;

    public sealed record ChangeVacation(VacationChange Change) : MenuAction;

    /// <summary> The page of the cleaning of a bathroom, opened from the valve item of the page. </summary>
    public sealed record Cleaning(string PageId, string EntityId) : MenuAction;

    public sealed record ChangeCleaning(string PageId, string EntityId, CleaningChange Change) : MenuAction;

    /// <summary> The page of notifications: how each category is sent. </summary>
    public sealed record Notifications : MenuAction;

    /// <param name="Mode"> The mode the button sets, not "the next one": a press on an old message sets what it showed. </param>
    public sealed record ChangeNotifications(NotificationCategory Category, NotificationMode Mode) : MenuAction;

    /// <summary> The page of all meters: the readings and the consumption for the period. </summary>
    public sealed record Meters(MeterPeriod Period) : MenuAction;

    /// <param name="Year"> The table of the last 12 months instead of the short statistics. </param>
    public sealed record Meter(string EntityId, bool Year) : MenuAction;

    /// <summary>
    /// The keypad of a reading: every button carries the digits it leads to, the server keeps nothing between the presses.
    /// </summary>
    /// <param name="Opened"> When the keypad was opened: a keypad left in an old message does not save. </param>
    public sealed record MeterInput(string EntityId, DateTimeOffset Opened, string Digits) : MenuAction;

    public sealed record SaveMeter(string EntityId, DateTimeOffset Opened, string Digits) : MenuAction;

    /// <summary> The clients of the router. </summary>
    /// <param name="Connected"> Those in the network now; false - the others. </param>
    public sealed record Network(bool Connected) : MenuAction;

    /// <param name="Mac"> <see cref="SmartHome.Core.Network.NetworkHost.Mac"/>. </param>
    public sealed record NetworkHost(string Mac) : MenuAction;

    /// <param name="Policy"> The id of a policy of the router; null - the default one. </param>
    public sealed record SetNetworkPolicy(string Mac, string? Policy) : MenuAction;

    public string Serialize() => this switch
    {
        Dashboard => "home",
        OpenPage x => Join("p", x.PageId),
        Switch {Confirmed: { } confirmed} x => Join("t", x.PageId, x.EntityId, Number((int)x.Command), Number(confirmed.ToUnixTimeSeconds())),
        Switch x => Join("t", x.PageId, x.EntityId, Number((int)x.Command)),
        AskValve x => Join("va", x.PageId, x.EntityId, x.Command.ToString()),
        RunValve x => Join("vr", x.PageId, x.EntityId, x.Command == ValveCommand.Close ? "1" : x.Warned ? "2" : "0", Number(x.Asked.ToUnixTimeSeconds())),
        Automations => "a",
        SwitchAutomation x => Join("a", x.AutomationId, Flag(x.IsOn)),
        Schedules => "s",
        SwitchSchedule x => Join("s", x.AutomationId, Flag(x.IsOn)),
        OpenRun x => Join("sr", x.AutomationId, Number(x.RuleIndex)),
        ChangeRun x => Join("sc", x.AutomationId, Number(x.RuleIndex), Number(x.RunTime.ToUnixTimeSeconds()), x.Change.ToString()),
        Vacation => "v",
        ChangeVacation x => Join("v", x.Change.ToString()),
        Cleaning x => Join("c", x.PageId, x.EntityId),
        ChangeCleaning x => Join("cc", x.PageId, x.EntityId, x.Change.ToString()),
        Notifications => "n",
        ChangeNotifications x => Join("n", x.Category.ToString(), x.Mode.ToString()),
        Meters x => Join("m", x.Period.ToString()),
        Meter x => Join(x.Year ? "my" : "mt", x.EntityId),
        MeterInput x => Join("mk", x.EntityId, Number(x.Opened.ToUnixTimeSeconds()), x.Digits),
        SaveMeter x => Join("ms", x.EntityId, Number(x.Opened.ToUnixTimeSeconds()), x.Digits),
        Network x => Join("w", Flag(x.Connected)),
        NetworkHost x => Join("wh", x.Mac),
        SetNetworkPolicy x => Join("wp", x.Mac, x.Policy ?? ""),
        _ => throw new NotSupportedException(GetType().Name),
    };

    /// <summary> Unknown or malformed data is the dashboard. </summary>
    public static MenuAction Parse(string? data)
    {
        var parts = (data ?? "").Split(separator);

        return parts switch
        {
            ["p", var page] => new OpenPage(page),
            ["t", var page, var entity, var command] when SwitchCommands(command) is { } c => new Switch(page, entity, c),
            ["t", var page, var entity, var command, var confirmed] when SwitchCommands(command) is { } c && Time(confirmed) is { } time => new Switch(page, entity, c, time),
            ["va", var page, var entity, var command] when Enum.TryParse<ValveCommand>(command, out var c) => new AskValve(page, entity, c),
            ["vr", var page, var entity, "0", var asked] when Time(asked) is { } time => new RunValve(page, entity, ValveCommand.Open, time),
            ["vr", var page, var entity, "2", var asked] when Time(asked) is { } time => new RunValve(page, entity, ValveCommand.Open, time, Warned: true),
            ["vr", var page, var entity, "1", var asked] when Time(asked) is { } time => new RunValve(page, entity, ValveCommand.Close, time),
            ["a"] => new Automations(),
            ["a", var automation, "0" or "1"] => new SwitchAutomation(automation, parts[2] == "1"),
            ["s"] => new Schedules(),
            ["s", var automation, "0" or "1"] => new SwitchSchedule(automation, parts[2] == "1"),
            ["sr", var automation, var rule] when int.TryParse(rule, CultureInfo.InvariantCulture, out var index) => new OpenRun(automation, index),
            ["sc", var automation, var rule, var time, var change]
                when int.TryParse(rule, CultureInfo.InvariantCulture, out var index) && long.TryParse(time, CultureInfo.InvariantCulture, out var seconds) &&
                     seconds >= 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() && Enum.TryParse<RunChange>(change, out var c) && Enum.IsDefined(c)
                => new ChangeRun(automation, index, DateTimeOffset.FromUnixTimeSeconds(seconds), c),
            ["v"] => new Vacation(),
            ["v", var change] when Enum.TryParse<VacationChange>(change, out var c) && Enum.IsDefined(c) => new ChangeVacation(c),
            ["c", var page, var entity] => new Cleaning(page, entity),
            ["cc", var page, var entity, var change] when Enum.TryParse<CleaningChange>(change, out var c) && Enum.IsDefined(c) => new ChangeCleaning(page, entity, c),
            ["n"] => new Notifications(),
            ["n", var category, var mode]
                when Enum.TryParse<NotificationCategory>(category, out var c) && Enum.IsDefined(c) && Enum.TryParse<NotificationMode>(mode, out var m) && Enum.IsDefined(m)
                => new ChangeNotifications(c, m),
            ["m", var period] when Enum.TryParse<MeterPeriod>(period, out var p) && Enum.IsDefined(p) => new Meters(p),
            ["mt", var meter] => new Meter(meter, Year: false),
            ["my", var meter] => new Meter(meter, Year: true),
            ["mk", var meter, var opened, var digits] when Time(opened) is { } time && MeterReadingInput.IsValid(digits) => new MeterInput(meter, time, digits),
            ["ms", var meter, var opened, var digits] when Time(opened) is { } time && MeterReadingInput.IsValid(digits) => new SaveMeter(meter, time, digits),
            ["w", "0" or "1"] => new Network(parts[1] == "1"),
            ["wh", var mac] when MacFormat().IsMatch(mac) => new NetworkHost(mac),
            ["wp", var mac, ""] when MacFormat().IsMatch(mac) => new SetNetworkPolicy(mac, null),
            ["wp", var mac, var policy] when MacFormat().IsMatch(mac) && PolicyFormat().IsMatch(policy) => new SetNetworkPolicy(mac, policy),
            _ => new Dashboard(),
        };
    }

    private static SwitchCommand? SwitchCommands(string text) => text switch
    {
        "0" => SwitchCommand.Off,
        "1" => SwitchCommand.On,
        "2" => SwitchCommand.Toggle,
        _ => null,
    };

    private static DateTimeOffset? Time(string text) =>
        long.TryParse(text, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    public static int ByteLength(MenuAction action) => Encoding.UTF8.GetByteCount(action.Serialize());

    private static string Join(params string[] parts) => string.Join(separator, parts);

    private static string Flag(bool value) => value ? "1" : "0";

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    // Both become a part of a command of the router.
    [GeneratedRegex(@"^[0-9A-F]{12}\z")]
    private static partial Regex MacFormat();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,32}\z")]
    private static partial Regex PolicyFormat();
}

public enum VacationChange
{
    /// <summary> One more day; without a vacation - the rest of today. </summary>
    PlusDay,

    PlusWeek,

    /// <summary> One day less; the vacation ends when nothing is left. </summary>
    MinusDay,

    End,
}

public enum MeterPeriod
{
    ThisMonth,
    LastMonth,
    Year,
}

/// <summary> The cleaning lasts this long from the press; a press during the cleaning moves its end. </summary>
public enum CleaningChange
{
    HalfHour,
    Hour,
    TwoHours,
    End,
}
