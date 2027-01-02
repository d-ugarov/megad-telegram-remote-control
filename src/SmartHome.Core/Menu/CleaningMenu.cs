using SmartHome.Core.Home;
using SmartHome.Core.Valves;
using System.Globalization;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Menu;

/// <summary>
/// The cleaning of a bathroom from the menu: the button among the items of the page of its valve and the page of the
/// cleaning. Times are the local time of the house.
/// </summary>
public sealed class CleaningMenu(CleaningService cleaning, HouseClock clock)
{
    public bool IsAvailable => cleaning.IsAvailable;

    public string ButtonText(MenuItem item) =>
        cleaning.UntilOf(item.Entity) is { } until
            ? T($"{MenuTexts.CleaningMark} {item.Text} — until {Time(until)}")
            : $"{MenuTexts.CleaningMark} {item.Text}";

    public MenuPage Render(MenuPageNode page, MenuItem item)
    {
        var until = cleaning.UntilOf(item.Entity);

        var text = until is { } end
            ? T($"Until {Time(end)} the leak sensor does not close the valves. Then it does again, and if it is still wet, the valves are closed. A restart of the server ends the cleaning. A button below sets the end anew, from now.")
            : T($"The leak sensor closes the valves. During the cleaning it does not, for the time chosen below.");

        var buttons = new List<MenuButton>
        {
            Button(T($"30 min"), CleaningChange.HalfHour),
            Button(T($"1 h"), CleaningChange.Hour),
            Button(T($"2 h"), CleaningChange.TwoHours),
        };
        if (until != null)
            buttons.Add(Button(T($"⏹ End the cleaning"), CleaningChange.End));

        return new MenuPage($"{MenuTexts.CleaningMark} {item.Entity.Name}",
                            [text],
                            buttons,
                            [new MenuButton(MenuTexts.BackButton, new MenuAction.OpenPage(page.Id)), new MenuButton(MenuTexts.DashboardButton, new MenuAction.Dashboard())]);

        MenuButton Button(string buttonText, CleaningChange change) => new(buttonText, new MenuAction.ChangeCleaning(page.Id, item.Entity.Id, change));
    }

    public MenuPage Change(MenuPageNode page, MenuItem item, CleaningChange change)
    {
        if (change == CleaningChange.End)
            cleaning.EndCleaning(item.Entity);
        else
            cleaning.StartCleaning(item.Entity, Duration(change));

        return Render(page, item);
    }

    private static TimeSpan Duration(CleaningChange change) => change switch
    {
        CleaningChange.HalfHour => TimeSpan.FromMinutes(30),
        CleaningChange.Hour => TimeSpan.FromHours(1),
        CleaningChange.TwoHours => TimeSpan.FromHours(2),
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
    };

    private string Time(DateTimeOffset time) => clock.ToLocal(time).ToString("HH:mm", CultureInfo.InvariantCulture);
}
