using Microsoft.Extensions.Time.Testing;
using SmartHome.Core.Configuration;
using SmartHome.Core.Entities;
using SmartHome.Core.Events;
using SmartHome.Core.Home;
using SmartHome.Core.State;

namespace SmartHome.Tests.Unit;

/// <summary> A periodic reading takes seconds while one of the controllers is down; the house does not wait for it. </summary>
public class PolledStateTests
{
    private const string Light = "light.hall";

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
    private HomeState state = null!;

    [SetUp]
    public void SetUp() =>
        state = new HomeState(new HomeModel(new HomeOptions {Entities = [new EntityOptions {Id = Light, Name = "Hall", Type = EntityType.Switch}]}), new HomeEventBus(), time);

    [Test]
    public void SwitchedDuringTheReading_ReadingIsOld()
    {
        var startedAt = state.Moment;
        time.Advance(TimeSpan.FromSeconds(1));
        state.Set(Light, new OnOffValue(OnOff.On), StateSource.Rule);
        time.Advance(TimeSpan.FromSeconds(1));

        state.SetRead(Reading(OnOff.Off), startedAt);

        Assert.That(state.Get(Light)?.Value, Is.EqualTo(new OnOffValue(OnOff.On)));
    }

    [Test]
    public void SwitchedBeforeTheReading_ReadingWins()
    {
        state.Set(Light, new OnOffValue(OnOff.On), StateSource.Rule);
        time.Advance(TimeSpan.FromSeconds(1));

        state.SetRead(Reading(OnOff.Off), state.Moment);

        Assert.That(state.Get(Light), Is.EqualTo(new EntityState(new OnOffValue(OnOff.Off), time.GetUtcNow(), StateSource.Poll)));
    }

    [Test]
    public void TwoReadingsAtOnce_TheOneThatBeganLaterWins()
    {
        var poll = state.Moment;
        var page = state.Moment;

        state.SetRead(Reading(OnOff.On), page);
        state.SetRead(Reading(OnOff.Off), poll);

        Assert.That(state.Get(Light)?.Value, Is.EqualTo(new OnOffValue(OnOff.On)));
    }

    [Test]
    public void ReadingFromBeforeARestartOfTheDevice_Ignored()
    {
        var startedAt = state.Moment;
        state.Forget([Light]);

        state.SetRead(Reading(OnOff.On), startedAt);

        Assert.That(state.Get(Light), Is.Null);
    }

    [Test]
    public void SwapOfTwoLights_APollInTheMiddle_GroupStaysOn()
    {
        string[] lights = ["light.warm", "light.bright"];
        var entities = lights.Select(x => new EntityOptions {Id = x, Name = x, Type = EntityType.Switch})
                             .Append(new EntityOptions {Id = "group.light", Name = "Any", Type = EntityType.Group, Members = [.. lights]}).ToList();
        var home = new HomeState(new HomeModel(new HomeOptions {Entities = entities}), new HomeEventBus(), time);
        home.SetRead(new Dictionary<string, EntityValue> {[lights[0]] = new OnOffValue(OnOff.On), [lights[1]] = new OnOffValue(OnOff.Off)}, home.Moment);
        home.CompleteFirstReading();
        var atOnce = home.Get("group.light")?.Value;

        home.Set(lights[0], new OnOffValue(OnOff.Off), StateSource.Rule);
        home.CompleteFirstReading();

        Assert.Multiple(() =>
        {
            Assert.That(atOnce, Is.EqualTo(new OnOffValue(OnOff.On)), "the first reading does not wait to settle");
            Assert.That(home.Get("group.light")?.Value, Is.EqualTo(new OnOffValue(OnOff.On)), "the second light goes on in a moment");
        });
    }

    private static Dictionary<string, EntityValue> Reading(OnOff value) => new() {[Light] = new OnOffValue(value)};
}
