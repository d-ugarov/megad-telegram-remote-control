using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using SmartHome.Core.Configuration;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using SmartHome.Core.Home;
using SmartHome.Core.Valves;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Unit;

/// <summary> How long the leak protection is held back does not depend on the timer of the end. </summary>
public class CleaningServiceTests
{
    private static readonly DateTimeOffset start = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly HomeModel home = new(new HomeOptions
                                          {
                                              Entities =
                                              [
                                                  new EntityOptions {Id = "valve.shower", Name = "Shower water", Type = EntityType.Valve},
                                                  new EntityOptions {Id = "sensor.shower_leak", Name = "Shower leak", Type = EntityType.Sensor},
                                              ],
                                          });

    private IDeviceGateway gateway = null!;

    private Entity Valve => home.FindEntity("valve.shower")!;
    private Entity Sensor => home.FindEntity("sensor.shower_leak")!;

    [SetUp]
    public void SetUp()
    {
        gateway = Substitute.For<IDeviceGateway>();
        gateway.LeakSensorOf(Valve).Returns(Sensor);
    }

    [Test]
    public void TimerLate_OverByTheClock()
    {
        var time = new TimersNeverFire(start);
        var service = Create(time);
        service.StartCleaning(Valve, TimeSpan.FromMinutes(30));

        time.Advance(TimeSpan.FromMinutes(29));
        var during = service.HoldsBack(Valve, Sensor);
        time.Advance(TimeSpan.FromMinutes(1));
        var after = service.HoldsBack(Valve, Sensor);

        Assert.Multiple(() =>
        {
            Assert.That(during, Is.True);
            Assert.That(after, Is.False);
            Assert.That(service.UntilOf(Valve), Is.Null);
        });
    }

    [TestCase(5, TestName = "Clock corrected forward")]
    [TestCase(-5, TestName = "Clock corrected back")]
    public void ClockCorrected_LastsAsLongAsChosen(int hours)
    {
        var time = new JumpingClock(start);
        var service = Create(time);
        service.StartCleaning(Valve, TimeSpan.FromMinutes(30));

        time.Offset = TimeSpan.FromHours(hours);
        time.Inner.Advance(TimeSpan.FromMinutes(29));
        var during = service.HoldsBack(Valve, Sensor);
        time.Inner.Advance(TimeSpan.FromMinutes(1));

        Assert.Multiple(() =>
        {
            Assert.That(during, Is.True);
            Assert.That(service.HoldsBack(Valve, Sensor), Is.False);
        });
    }

    [Test]
    public void LongerThanTheLongestCleaning_Refused()
    {
        var service = Create(new TimersNeverFire(start));

        Assert.That(() => service.StartCleaning(Valve, CleaningService.MaxDuration + TimeSpan.FromMinutes(1)),
                    Throws.InstanceOf<ArgumentOutOfRangeException>());
    }

    private CleaningService Create(TimeProvider time)
    {
        var events = new HomeEventBus();
        var valves = new ValveService(gateway, events, time, NullLogger<ValveService>.Instance);
        return new CleaningService(home, gateway, valves, events, time, Options.Create(new CleaningSettings {Enabled = true}), NullLogger<CleaningService>.Instance);
    }

    private sealed class TimersNeverFire(DateTimeOffset now) : FakeTimeProvider(now)
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(_ => { }, state, dueTime, period);
    }
}
