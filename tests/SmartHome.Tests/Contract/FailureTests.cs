using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SmartHome.Core.Automations;
using SmartHome.Core.Devices;
using SmartHome.Core.Entities;
using SmartHome.Core.Home;
using SmartHome.Core.Menu;
using SmartHome.Core.Meters;
using SmartHome.Core.State;
using SmartHome.Core.Valves;
using SmartHome.Tests.Fakes;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Contract;

/// <summary> A person, an automation and a failure at the same moment. </summary>
public class FailureTests : FailureTestBase
{
    private static readonly MegaDCommand fanOff = new("1", 11, "0");

    [Test]
    public async Task PersonSwitchesTheFan_WhileTheAutomationsAreBusy_PersonWins()
    {
        var (due, held) = await BusyBeforeTheFanTimerAsync();

        // Before its time a person turns the fan off and on again: let it run.
        await OutputAsync("1", 11, false);
        await OutputAsync("1", 11, true);
        time.Advance(due - time.GetUtcNow());
        await Task.Delay(200);
        held.SetResult();
        await Task.Delay(700);

        Assert.That(Commands, Does.Not.Contain(fanOff), "a person has just turned the fan on");
    }

    [Test]
    public async Task LightOnAgain_WhileTheAutomationsAreBusy_TheTimerIsCancelledBeforeItFires()
    {
        var (due, held) = await BusyBeforeTheFanTimerAsync();

        // Nobody touches the fan itself: only the order of the work helps.
        await OutputAsync("1", 10, true);
        time.Advance(HomeState.GroupSettleTime);
        await WaitUntilAsync(() => Equals(factory.Services.GetRequiredService<HomeState>().Get("group.bathroom_light")?.Value, new OnOffValue(OnOff.On)), "the group is on");
        time.Advance(due - time.GetUtcNow());
        await Task.Delay(200);
        held.SetResult();
        await Task.Delay(700);

        Assert.That(Commands, Does.Not.Contain(fanOff), "somebody is in the bathroom again");
    }

    [Test]
    public async Task PageReadBeforeThePress_DoesNotCancelTheAutoOff()
    {
        Start(start, new() {["Automation:Enabled"] = "true"});
        await OutputAsync("1", 7, false);
        var held = new TaskCompletionSource();
        var waiting = new TaskCompletionSource();
        factory.Network.BeforeDeviceAnswers = (device, ct) =>
        {
            if (device.DeviceId != "2")
                return Task.CompletedTask;
            waiting.TrySetResult();
            return held.Task.WaitAsync(ct);
        };
        var page = Menu.HandleAsync(new MenuAction.OpenPage("now_on"), CancellationToken.None);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await OutputAsync("1", 7, true);
        await WaitUntilAsync(() => Engine.Pending.Any(x => x.Key == "auto_off:light.hall"), "auto-off");
        held.SetResult();
        await page;
        await Task.Delay(500);

        Assert.Multiple(() =>
        {
            Assert.That(factory.Services.GetRequiredService<HomeState>().Get("light.hall")?.Value, Is.EqualTo(new OnOffValue(OnOff.On)));
            Assert.That(Engine.Pending.Select(x => x.Key), Does.Contain("auto_off:light.hall"));
        });
    }

    [Test]
    public async Task MeterRound_OldPollAfterAFreshPage_NoWaterFromNowhere()
    {
        // The real flat: the meters are on MegaD-1, read first; the poll then waits for the other two.
        House.Real.EnsureAvailable();
        Start(start, new() {["Meters:Enabled"] = "true", ["Home:StatePollInterval"] = "00:00:10", ["MegaD:RequestTimeout"] = "00:00:10"}, _ => SetCounters(65534), House.Real);
        var meters = factory.Services.GetRequiredService<MeterService>();
        var meter = factory.Services.GetRequiredService<HomeModel>().Meters.First(x => x.Meter!.CountsPulses);
        Assert.That(await meters.EnterAsync(meter, 100m, CancellationToken.None), Is.EqualTo(EntryResult.Saved));
        SetCounters(65535);
        var held = new TaskCompletionSource();
        var waiting = new TaskCompletionSource();
        factory.Network.BeforeDeviceAnswers = (device, ct) =>
        {
            if (device.DeviceId != "2")
                return Task.CompletedTask;
            waiting.TrySetResult();
            return held.Task.WaitAsync(ct);
        };
        time.Advance(TimeSpan.FromSeconds(10));
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));

        SetCounters(0);
        await meters.RefreshAsync([meter], CancellationToken.None);
        held.SetResult();
        await Task.Delay(700);

        Assert.That(meters.ReadingOf(meter).Value, Is.LessThan(101m));
    }

    [Test]
    public async Task RealHome_EntranceLongPress_MegaD2Down_ItIsNotAskedForEveryCommand()
    {
        House.Real.EnsureAvailable();
        Start(start, house: House.Real);
        factory.Network.Devices["2"].IsOffline = true;
        factory.Network.Devices["3"].Set(22, true);
        var requests = new Dictionary<string, int>();
        factory.Network.BeforeDeviceAnswers = (device, _) =>
        {
            lock (requests)
                requests[device.DeviceId] = requests.GetValueOrDefault(device.DeviceId) + 1;
            return Task.CompletedTask;
        };

        var response = await client.GetAsync("/megad/1?pt=15&m=2&cnt=3");

        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(200));
            Assert.That(factory.Network.Devices["3"].IsOn(22), Is.False, "the shower light is off");
            Assert.That(requests.GetValueOrDefault("2"), Is.LessThanOrEqualTo(2),
                        "every request to a controller that does not answer costs MegaD:RequestTimeout (2 s) before the answer to the press");
        });
    }

    [Test]
    public async Task Restart_LightWentOffWhileDown_FanNotTurnedOnByTheSavedCheck()
    {
        var settings = new Dictionary<string, string?> {["Automation:Enabled"] = "true", ["Home:StatePollInterval"] = "00:00:10"};
        Start(start, settings, x => x.Network.Devices["1"].Set(11, false));
        await OutputAsync("1", 10, false);
        await OutputAsync("2", 12, false);
        await OutputAsync("1", 11, false);
        time.Advance(HomeState.GroupSettleTime);
        await WaitUntilAsync(() => factory.Services.GetRequiredService<HomeState>().Get("group.bathroom_light") != null, "the group is known");
        await OutputAsync("1", 10, true);
        time.Advance(HomeState.GroupSettleTime);
        var engine = factory.Services.GetRequiredService<AutomationEngine>();
        await WaitUntilAsync(() => engine.Pending.Any(x => x.Key == "held:bathroom_fan:0"), "the check is scheduled");

        await StopAsync();

        // Three minutes later the person left and turned the light off by the fallback of the controller: the server was down.
        Start(start + TimeSpan.FromMinutes(6), settings, x =>
        {
            x.Network.Devices["1"].Set(10, false);
            x.Network.Devices["1"].Set(11, false);
            // The controllers take their time: the check must wait for them.
            x.Network.BeforeDeviceAnswers = (_, cancellationToken) => Task.Delay(200, cancellationToken);
        });
        await Task.Delay(2000);

        Assert.That(Commands, Does.Not.Contain(new MegaDCommand("1", 11, "1")), "the fan is not turned on in an empty, dark bathroom");
    }

    [Test]
    public async Task RealHome_ShowerAt3AM_FanKeepsRunningWhileTheLightIsOn()
    {
        House.Real.EnsureAvailable();
        Start(new DateTimeOffset(2026, 10, 11, 2, 40, 0, TimeSpan.FromHours(3)), new() {["Automation:Enabled"] = "true", ["Automation:SchedulesEnabled"] = "true"}, house: House.Real);
        var megaD3 = factory.Network.Devices["3"];
        await OutputAsync("3", 22, false);
        await OutputAsync("3", 23, false);
        await OutputAsync("3", 24, false);
        time.Advance(HomeState.GroupSettleTime);
        await WaitUntilAsync(() => factory.Services.GetRequiredService<HomeState>().Get("group.shower_light") != null, "the group is known");

        await OutputAsync("3", 23, true);
        time.Advance(HomeState.GroupSettleTime);
        var engine = factory.Services.GetRequiredService<AutomationEngine>();
        await WaitUntilAsync(() => engine.Pending.Any(x => x.Key == "held:shower_fan:0"), "the check is scheduled");
        await AdvanceAsync(TimeSpan.FromMinutes(6), TimeSpan.FromSeconds(10));
        var fanAfter5Minutes = megaD3.IsOn(24);
        await AdvanceAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(fanAfter5Minutes, Is.True, "the automation turned the fan on");
            Assert.That(megaD3.IsOn(23), Is.True, "the light is still on: somebody is in the shower");
            Assert.That(megaD3.IsOn(24), Is.True, $"the fan runs at 03:16; commands: {string.Join(", ", Commands)}");
        });
    }

    [Test]
    public async Task ControllerDownForMoreThan12Hours_AutomationGivesUp_OwnerTold()
    {
        Start(new DateTimeOffset(2026, 10, 10, 20, 59, 0, TimeSpan.FromHours(1)), new() {["Automation:Enabled"] = "true", ["Automation:SchedulesEnabled"] = "true"},
              x => x.Network.Devices["2"].Set(11, false));
        await Engine.SwitchAsync(Automation.AutoOffId, false, CancellationToken.None);
        MegaD2.IsOffline = true;
        time.Advance(TimeSpan.FromMinutes(1));
        await WaitUntilAsync(() => Engine.Pending.Any(x => x.Key == "retry:heater.floor"), "sent again later");
        // The runs of the night would replace the command.
        foreach (var rule in factory.Services.GetRequiredService<HomeModel>().FindAutomation("floor_heating")!.Rules)
            await Engine.ChangeRunAsync(rule, Engine.NextRun(rule) is {Work: DelayedWork.Run run} ? run.Time : default, RunChange.Skip, CancellationToken.None);
        await AdvanceAsync(TimeSpan.FromHours(12.2), TimeSpan.FromMinutes(1));

        await WaitUntilAsync(() => Sent().Any(x => x.StartsWith("⚠️ Floor heating → Floor heating: on not done, given up after 12 h", StringComparison.Ordinal)), "the owner is told");
    }

    [Test]
    public async Task AutomationTurnedOnTwice_DoesNotUndoWhatAPersonDid()
    {
        Start(start, new() {["Automation:Enabled"] = "true"}, x => x.Network.Devices["1"].Set(11, false));
        await OutputAsync("1", 10, false);
        await OutputAsync("2", 12, false);
        await OutputAsync("1", 11, false);
        time.Advance(HomeState.GroupSettleTime);
        await OutputAsync("1", 10, true);
        await AdvanceAsync(TimeSpan.FromMinutes(6), TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => Commands.Contains(new MegaDCommand("1", 11, "1")), "the fan is on");
        await OutputAsync("1", 11, false);
        await Task.Delay(200);

        await Menu.HandleAsync(new MenuAction.SwitchAutomation("bathroom_fan", IsOn: true), CancellationToken.None);
        await AdvanceAsync(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10));

        Assert.That(Commands.Count(x => x == new MegaDCommand("1", 11, "1")), Is.EqualTo(1));
    }

    [Test]
    public async Task ControllerIsBack_PressesWorkWithinSeconds_NotAtTheNextPoll()
    {
        // The switch is on the first controller, its lights are on the second.
        Start(start, new() {["Home:StatePollInterval"] = "00:01:00"}, x => x.Network.Devices["2"].Set(7, false));
        await Task.Delay(300);
        MegaD2.IsOffline = true;
        for (var i = 0; i < 2; i++)
            await Menu.HandleAsync(new MenuAction.OpenPage("living_room"), CancellationToken.None);
        MegaD2.IsOffline = false;

        await AdvanceAsync(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1));
        await Menu.HandleAsync(new MenuAction.Switch("living_room", "light.living_room_chandelier", SwitchCommand.On), CancellationToken.None);

        Assert.That(Commands, Is.EqualTo(new[] {new MegaDCommand("2", 7, "1")}));
    }

    [Test]
    public async Task RealHome_LightJustTurnedOffBefore3AM_TheTimerOfTheFanDecides()
    {
        // The light on 02:30-02:50, the fan with it: the fan goes off half an hour after the light, not at 03:00.
        House.Real.EnsureAvailable();
        Start(new DateTimeOffset(2026, 10, 11, 2, 29, 0, TimeSpan.FromHours(3)), new() {["Automation:Enabled"] = "true", ["Automation:SchedulesEnabled"] = "true"}, house: House.Real);
        var fan = new MegaDCommand("3", 24, "0");
        foreach (var port in new[] {22, 23, 24})
            await OutputAsync("3", port, false);
        time.Advance(HomeState.GroupSettleTime);
        await WaitUntilAsync(() => factory.Services.GetRequiredService<HomeState>().Get("group.shower_light") != null, "the group is known");
        await OutputAsync("3", 24, true);
        await OutputAsync("3", 23, true);
        await AdvanceAsync(TimeSpan.FromMinutes(19), TimeSpan.FromSeconds(10));
        await OutputAsync("3", 23, false);
        await AdvanceAsync(TimeSpan.FromMinutes(20), TimeSpan.FromSeconds(10));
        var at0308 = Commands.Contains(fan);
        await AdvanceAsync(TimeSpan.FromMinutes(12), TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(at0308, Is.False, "03:08: the timer is still running");
            Assert.That(Commands.Count(x => x == fan), Is.EqualTo(1), "03:20: the timer turns it off");
        });
    }

    [Test]
    public async Task RealHome_FanLeftOnInTheDark_OffAt3AM()
    {
        House.Real.EnsureAvailable();
        Start(new DateTimeOffset(2026, 10, 11, 2, 50, 0, TimeSpan.FromHours(3)), new() {["Automation:Enabled"] = "true", ["Automation:SchedulesEnabled"] = "true"}, house: House.Real);
        foreach (var port in new[] {22, 23})
            await OutputAsync("3", port, false);
        time.Advance(HomeState.GroupSettleTime);
        await OutputAsync("3", 24, true);
        await AdvanceAsync(TimeSpan.FromMinutes(9), TimeSpan.FromSeconds(10));
        var at0259 = factory.Network.Devices["3"].IsOn(24);
        await AdvanceAsync(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(10));

        await WaitUntilAsync(() => !factory.Network.Devices["3"].IsOn(24), "the fan is off");
        Assert.That(at0259, Is.True, "not before its time");
    }

    [Test]
    public async Task RealHome_ShowerDoubleClick_FanFirst_ThenTheTowelRail()
    {
        // One switch in the shower: the first double click - the fan, the next one, with the fan on already, - warmer.
        House.Real.EnsureAvailable();
        Start(start, house: House.Real);
        var shower = factory.Network.Devices["3"];
        shower.Set(24, false);
        shower.Set(13, false);

        await client.GetAsync("/megad/3?pt=17&click=2&cnt=7");
        var first = Commands.ToList();
        await client.GetAsync("/megad/3?pt=17&click=2&cnt=9");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new[] {new MegaDCommand("3", 24, "1")}));
            Assert.That(Commands.Skip(1), Is.EqualTo(new[] {new MegaDCommand("3", 13, "1")}));
        });
    }

    /// <summary>
    /// The light of the bathroom is off, its fan goes off in half a minute; the automations wait for the slow controller of the bedroom.
    /// </summary>
    private async Task<(DateTimeOffset Due, TaskCompletionSource Held)> BusyBeforeTheFanTimerAsync()
    {
        Start(start, new() {["Automation:Enabled"] = "true", ["MegaD:RequestTimeout"] = "00:00:10"});
        await OutputAsync("1", 10, false);
        await OutputAsync("2", 12, false);
        await OutputAsync("1", 11, false);
        await OutputAsync("2", 9, false);
        time.Advance(HomeState.GroupSettleTime);
        await WaitUntilAsync(() => factory.Services.GetRequiredService<HomeState>().Get("group.bathroom_light") != null, "the group");
        await OutputAsync("2", 9, true);
        await WaitUntilAsync(() => Engine.Pending.Any(x => x.Key == "auto_off:light.bedroom"), "auto-off of the bedroom");
        time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromMinutes(31));

        // A short visit: the fan is to go off 30 min after the light, half a minute after the bedroom light.
        await OutputAsync("1", 11, true);
        await OutputAsync("1", 10, true);
        time.Advance(TimeSpan.FromSeconds(80));
        await Task.Delay(200);
        await OutputAsync("1", 10, false);
        time.Advance(HomeState.GroupSettleTime);
        await WaitUntilAsync(() => Engine.Pending.Any(x => x.Key == "fan.bathroom.off"), "the fan off is scheduled");
        var due = Engine.Pending.Single(x => x.Key == "fan.bathroom.off").Due;
        var bedroom = Engine.Pending.Single(x => x.Key == "auto_off:light.bedroom").Due;
        Assert.That(bedroom, Is.LessThan(due), "the setup");

        // The other controller is slow: the automations wait for it on the bedroom light.
        var (waiting, held) = Hold("2");
        time.Advance(bedroom - time.GetUtcNow());
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        return (due, held);
    }

    /// <summary> The controller does not answer until told to. </summary>
    private (Task Waiting, TaskCompletionSource Held) Hold(string deviceId)
    {
        var held = new TaskCompletionSource();
        var waiting = new TaskCompletionSource();
        factory.Network.BeforeDeviceAnswers = (device, cancellationToken) =>
        {
            if (device.DeviceId != deviceId)
                return Task.CompletedTask;
            waiting.TrySetResult();
            return held.Task.WaitAsync(cancellationToken);
        };
        return (waiting.Task, held);
    }
}
