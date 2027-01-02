using SmartHome.Core.Automations;
using SmartHome.Core.Entities;
using SmartHome.Core.Menu;
using SmartHome.Core.Notifications;

namespace SmartHome.Tests.Unit;

public class MenuActionTests
{
    private static readonly MenuAction[] actions =
    [
        new MenuAction.Dashboard(),
        new MenuAction.OpenPage("rooms"),
        new MenuAction.Switch("hall", "light.hall", SwitchCommand.On),
        new MenuAction.Switch("hall", "light.hall", SwitchCommand.Toggle),
        new MenuAction.Switch("engineering", "power.main_contactor", SwitchCommand.Off, new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero)),
        new MenuAction.AskValve("water", "valve.bathroom", ValveCommand.Close),
        new MenuAction.RunValve("water", "valve.bathroom", ValveCommand.Open, new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero)),
        new MenuAction.RunValve("water", "valve.bathroom", ValveCommand.Open, new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero), Warned: true),
        new MenuAction.RunValve("water", "valve.bathroom", ValveCommand.Close, new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero)),
        new MenuAction.Automations(),
        new MenuAction.SwitchAutomation("bathroom_fan", IsOn: true),
        new MenuAction.Schedules(),
        new MenuAction.SwitchSchedule("floor_heating", IsOn: false),
        new MenuAction.OpenRun("floor_heating", 4),
        new MenuAction.ChangeRun("floor_heating", 1, new DateTimeOffset(2026, 10, 11, 0, 0, 0, TimeSpan.Zero), RunChange.EarlierQuarter),
        new MenuAction.Vacation(),
        new MenuAction.ChangeVacation(VacationChange.MinusDay),
        new MenuAction.Cleaning("water", "valve.bathroom"),
        new MenuAction.ChangeCleaning("water", "valve.bathroom", CleaningChange.TwoHours),
        new MenuAction.Notifications(),
        new MenuAction.ChangeNotifications(NotificationCategory.Automation, NotificationMode.Silent),
        new MenuAction.Meters(MeterPeriod.LastMonth),
        new MenuAction.Meter("meter.bathroom_cold_water", Year: false),
        new MenuAction.Meter("meter.bathroom_cold_water", Year: true),
        new MenuAction.MeterInput("meter.bathroom_cold_water", new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero), ""),
        new MenuAction.MeterInput("meter.bathroom_cold_water", new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero), "0.5"),
        new MenuAction.SaveMeter("meter.electricity_day", new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero), "123456789.123"),
        new MenuAction.Network(Connected: false),
        new MenuAction.NetworkHost("02000000000A"),
        new MenuAction.SetNetworkPolicy("02000000000A", "Policy0"),
        new MenuAction.SetNetworkPolicy("02000000000A", null),
    ];

    [TestCaseSource(nameof(actions))]
    public void SerializeAndParse_RoundTrip(MenuAction action)
    {
        Assert.That(MenuAction.Parse(action.Serialize()), Is.EqualTo(action));
    }

    // Buttons of messages sent by master carry GUIDs: after the release they open the dashboard.
    [TestCase("6f3a7c2e-2f4b-5d1e-9a3c-1b2c3d4e5f60")]
    [TestCase(null)]
    [TestCase("")]
    [TestCase("t:hall")]
    [TestCase("t:hall:light.hall", TestName = "Switch without a command")]
    [TestCase("t:hall:light.hall:3", TestName = "Undefined switch command")]
    [TestCase("vr:water:valve.bathroom:0", TestName = "Yes without the time of the question")]
    [TestCase("a:bathroom_fan:on", TestName = "Automation without a flag")]
    [TestCase("va:water:valve.bathroom:Explode")]
    [TestCase("a:bathroom_fan:extra")]
    [TestCase("sc:floor_heating:0:99999999999999:Skip", TestName = "Run time past the last date")]
    [TestCase("sc:floor_heating:0:-1:Skip", TestName = "Negative run time")]
    [TestCase("sc:floor_heating:0:1791676800:7", TestName = "Undefined change")]
    [TestCase("sr:floor_heating:first", TestName = "Rule index is not a number")]
    [TestCase("v:17", TestName = "Undefined vacation change")]
    [TestCase("cc:water:valve.bathroom:5", TestName = "Undefined cleaning change")]
    [TestCase("cc:water:valve.bathroom:FiveHours", TestName = "Unknown cleaning duration")]
    [TestCase("c:water", TestName = "Cleaning without a valve")]
    [TestCase("n:Events:Loud", TestName = "Unknown notification mode")]
    [TestCase("n:Events:5", TestName = "Undefined notification mode")]
    [TestCase("n:9:Off", TestName = "Undefined notification category")]
    [TestCase("n:Events", TestName = "Notification category without a mode")]
    [TestCase("m:Week", TestName = "Unknown meter period")]
    [TestCase("m:7", TestName = "Undefined meter period")]
    [TestCase("mk:meter.bathroom_cold_water:1791676800:12a", TestName = "Letters in a reading")]
    [TestCase("mk:meter.bathroom_cold_water:1791676800:1.2.3", TestName = "Two points in a reading")]
    [TestCase("ms:meter.bathroom_cold_water:1791676800:1234567890", TestName = "Ten digits before the point")]
    [TestCase("ms:meter.bathroom_cold_water:1791676800:1.2345", TestName = "Four digits after the point")]
    [TestCase("ms:meter.bathroom_cold_water:1791676800:007", TestName = "Leading zeros")]
    [TestCase("ms:meter.bathroom_cold_water:-5:1", TestName = "Negative keypad time")]
    [TestCase("ms:meter.bathroom_cold_water:1", TestName = "Save without the keypad time")]
    [TestCase("wh:02:00:00:00:00:0a", TestName = "MAC with separators")]
    [TestCase("wp:02000000000A:Policy0 deny", TestName = "Extra words in a command of the router")]
    [TestCase("wp:02000000000A:Policy0\nreboot", TestName = "Extra line in a command of the router")]
    public void Unknown_IsDashboard(string? data)
    {
        Assert.That(MenuAction.Parse(data), Is.EqualTo(new MenuAction.Dashboard()));
    }
}
