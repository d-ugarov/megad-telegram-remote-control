using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Menu;

/// <summary>
/// A page of the menu as data: information (title and text, read only) and actions (buttons, one per row, and the
/// footer row). Clients only draw it - the Telegram bot now, the REST API later.
/// </summary>
public sealed record MenuPage(string Title, IReadOnlyList<string> Paragraphs, IReadOnlyList<MenuButton> Buttons, IReadOnlyList<MenuButton> Footer)
{
    /// <summary> Tables after the paragraphs: lines aligned by spaces, shown in a fixed-width font. </summary>
    public IReadOnlyList<string> Tables { get; init; } = [];

    /// <summary> Rows of several buttons after <see cref="Buttons"/>, e.g. a keypad. </summary>
    public IReadOnlyList<IReadOnlyList<MenuButton>> Grid { get; init; } = [];
}

public sealed record MenuButton(string Text, MenuAction Action);

public static class MenuTexts
{
    public static string Dashboard => T($"Dashboard");
    public static string DashboardButton => T($"🔼 Dashboard");
    public static string BackButton => T($"↩ Back");
    public const string SubPageMark = " ▶";
    public static string Yes => T($"✅ Yes");
    public static string No => T($"✖️ No");
    public static string SensorWet => T($"⚠️ The leak sensor is wet or was a few minutes ago. It does not fire again while it is wet: the controller will not close the valves by itself.");
    public const string PulseRunning = "⏳";
    public static string Automations => T($"⚙️ Automations");
    public static string AutomationsButton => T($"⚙️ Automations");
    public static string NothingScheduled => T($"Nothing is scheduled.");
    public static string Scheduled => T($"Scheduled:");
    public const string AutomationOn = "🟢";
    public const string AutomationOff = "🔘";
    public static string Schedules => T($"🕒 Schedules");
    public static string SchedulesButton => T($"🕒 Schedules");
    public static string Vacation => T($"🏖 Vacation");
    public static string VacationButton => T($"🏖 Vacation");
    public const string CleaningMark = "🧽";
    public static string Notifications => T($"🔔 Notifications");
    public static string NotificationsButton => T($"🔔 Notifications");
    public static string Meters => T($"📊 Meters");
    public static string MetersButton => T($"📊 Meters");
    public static string Network => T($"🌐 Network");
    public static string NetworkButton => T($"🌐 Network");
    public const string Water = "💧";
    public const string Electricity = "⚡";
}
