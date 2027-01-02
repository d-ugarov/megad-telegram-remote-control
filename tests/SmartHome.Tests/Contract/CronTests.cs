using SmartHome.Tests.Infrastructure;
using System.Globalization;

namespace SmartHome.Tests.Contract;

/// <summary>
/// The schedules are run by the server; the Cron of a controller only backs up what must not stay on: it turns the same switch off a
/// few minutes later, in case the server is down. It never turns anything on: that would go past the vacation and the skipped runs.
/// </summary>
public class CronTests
{
    private static readonly TimeSpan margin = TimeSpan.FromMinutes(15);

    [Test]
    public void RealHouse_TheCronOfTheControllers_OnlyTurnsOff_SoonAfterTheServer()
    {
        House.Real.EnsureAvailable();

        var cron = House.Real.Cron;
        var schedules = House.Real.Schedules;

        Assert.Multiple(() =>
        {
            Assert.That(cron, Is.Not.Empty, "the dumps have the Cron pages");
            Assert.That(cron.Where(x => x.On), Is.Empty, "turned on by a controller");
            Assert.That(cron.Where(x => !schedules.Any(s => s.Relay == x.Relay && !s.On && s.Days == x.Days && IsSoonAfter(x.At, s.At))), Is.Empty,
                        "not a backup of a schedule of the server");
        });
    }

    private static bool IsSoonAfter(string later, string earlier) => Time(later) - Time(earlier) is var pause && pause > TimeSpan.Zero && pause <= margin;

    private static TimeSpan Time(string at) => TimeSpan.ParseExact(at, "hh\\:mm", CultureInfo.InvariantCulture);
}
