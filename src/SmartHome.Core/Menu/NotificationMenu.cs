using SmartHome.Core.Notifications;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Menu;

/// <summary> The page of notifications: a button per category that can be turned down; a press moves it on → silent → off → on. </summary>
public sealed class NotificationMenu(NotificationPreferences preferences)
{
    public bool IsAvailable => preferences.IsAvailable;

    public MenuPage Render()
    {
        var buttons = NotificationPreferences.Adjustable.Select(Button).ToList();

        return new MenuPage(MenuTexts.Notifications,
                            [
                                T($"Security (leaks, valves, the cleaning) and System (restarts of the controllers, failed commands, the server) always arrive, with a sound."),
                                T($"Events — presses and commands of the switches; Automation — automations and schedules; Meters — the meters. A press switches the category: on → silent → off."),
                            ],
                            buttons,
                            [new MenuButton(MenuTexts.DashboardButton, new MenuAction.Dashboard())]);
    }

    public async Task<MenuPage> ChangeAsync(NotificationCategory category, NotificationMode mode)
    {
        if (NotificationPreferences.Adjustable.Contains(category))
            await preferences.SetAsync(category, mode);

        return Render();
    }

    private MenuButton Button(NotificationCategory category)
    {
        var mode = preferences.ModeOf(category);
        var name = Word(category.ToString());
        var text = mode switch
        {
            NotificationMode.On => T($"🔔 {name} — on"),
            NotificationMode.Silent => T($"🔕 {name} — silent"),
            _ => T($"🚫 {name} — off"),
        };

        return new MenuButton(text, new MenuAction.ChangeNotifications(category, Next(mode)));
    }

    private static NotificationMode Next(NotificationMode mode) => mode switch
    {
        NotificationMode.On => NotificationMode.Silent,
        NotificationMode.Silent => NotificationMode.Off,
        _ => NotificationMode.On,
    };
}
