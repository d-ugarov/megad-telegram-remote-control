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

/// <summary>
/// Water and what must not be done by mistake, when something goes wrong at the same moment: a restart in the middle of a check, a
/// controller without power, a database that does not save, an old message in the chat.
/// </summary>
public class WaterFailureTests : FailureTestBase
{
    [Test]
    public async Task EndedFromTheMenu_ServerRestartsBeforeTheCheckIsDone_LeakLeftToTheController()
    {
        Start(start);
        await CleanAsync(CleaningChange.TwoHours);
        factory.Network.BeforeDeviceAnswers = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        await CleanAsync(CleaningChange.End);
        await StopAsync();

        Start(start + TimeSpan.FromMinutes(1));
        var response = await client.GetAsync(Leak);

        Assert.That((int)response.StatusCode, Is.EqualTo(204), "the cleaning was ended by a person");
    }

    [Test]
    public async Task End_OneDryReading_TwoFailed_NotTakenForDry()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        await client.GetAsync(Leak);
        MegaD1.Set(6, false);
        var reads = 0;
        factory.Network.BeforeDeviceAnswers = (device, _) =>
        {
            if (device.DeviceId == "1" && Interlocked.Increment(ref reads) > 1)
                MegaD1.IsOffline = true;
            return Task.CompletedTask;
        };

        time.Advance(TimeSpan.FromMinutes(30));
        await AdvanceAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1));

        Assert.That(Sent(), Has.None.Contains("the leak sensor closes the valves again"), "one reading of a flickering contact is not dry");
    }

    [Test]
    public async Task End_Wet_ControllerRestartsDuringThePulse_ClosedAgain()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.Set(6, true);
        time.Advance(TimeSpan.FromMinutes(30));
        await WaitUntilAsync(() => Commands.Contains(closeValves), "the first close");

        // Two seconds into the pulse of 25 s the controller loses power for a moment: its relays are off, the drive stopped half way.
        time.Advance(TimeSpan.FromSeconds(2));
        await client.GetAsync("/megad/1?st=1");
        await AdvanceAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(5));

        Assert.That(Commands.Count(x => x == closeValves), Is.GreaterThan(1), "the valves did not close completely");
    }

    [Test]
    public async Task DatabaseDisappeared_OwnerTold()
    {
        Start(start);
        await factory.WaitForBotAsync();
        await StopAsync();
        File.Delete(Path.Combine(data, "home.db"));

        Start(start + TimeSpan.FromDays(1));
        await factory.WaitForBotAsync();
        await Task.Delay(500);

        Assert.Multiple(() =>
        {
            Assert.That(Sent(), Has.One.StartsWith("⚠️ The database was missing or empty"), "the history is gone, there are backups: somebody has to look");
            Assert.That(Directory.GetFiles(Path.Combine(data, "backup"), "home-*.db", SearchOption.AllDirectories).Where(x => x.Contains("kept-")), Is.Not.Empty, "the good copies are out of the way of the rotation");
        });
    }

    [Test]
    public async Task Cleaning_Over_SensorWet_ControllerDown_ValvesClosedWhenItIsBack([Values(1, 3)] int minutesDown)
    {
        Start(start, new() {["Cleaning:Enabled"] = "true"});
        var megaD1 = factory.Network.Devices["1"];
        await Menu.HandleAsync(new MenuAction.ChangeCleaning("bathroom_water", "valve.bathroom", CleaningChange.HalfHour), CancellationToken.None);
        megaD1.Set(6, true);
        var held = await client.GetAsync("/megad/1?pt=6&cnt=4");

        megaD1.IsOffline = true;
        time.Advance(TimeSpan.FromMinutes(30));
        await AdvanceAsync(TimeSpan.FromMinutes(minutesDown), TimeSpan.FromSeconds(1));
        megaD1.IsOffline = false;
        await AdvanceAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That((int)held.StatusCode, Is.EqualTo(200), "the leak was held back during the cleaning");
            Assert.That(megaD1.IsOn(6), Is.True, "the sensor is still wet");
            Assert.That(Commands, Does.Contain(new MegaDCommand("1", 6, "d")), "the valves are closed once the controller answers again");
        });
    }

    [Test]
    public async Task LeakWhileTheServerWasDown_SensorWetInThePoll_OwnerTold()
    {
        Start(start, new() {["Home:StatePollInterval"] = "00:00:10", ["Notifications:HealthEnabled"] = "true"}, x => x.Network.Devices["1"].Set(6, true));
        await factory.WaitForBotAsync();
        await AdvanceAsync(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(5));

        var texts = factory.Network.Telegram.Calls.Where(x => x.Method == "sendMessage").Select(x => x.Body["text"]!.GetValue<string>()).ToList();
        Assert.That(texts.Where(x => x.Contains("Leak sensor", StringComparison.Ordinal)), Is.Not.Empty, $"notifications sent: {string.Join(" | ", texts)}");
    }

    [Test]
    public async Task RealHome_MainContactor_OnePressInNowOn_AsksFirst()
    {
        House.Real.EnsureAvailable();
        Start(start, house: House.Real);
        factory.Network.Devices["1"].Set(8, true);

        var nowOn = await Menu.HandleAsync(new MenuAction.OpenPage("now_on"), CancellationToken.None);
        var button = nowOn.Buttons.Single(x => x.Action is MenuAction.Switch {EntityId: "power.main_contactor"});
        await Menu.HandleAsync(button.Action, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Commands, Is.Empty, "no command before a confirmation");
            Assert.That(factory.Network.Devices["1"].IsOn(8), Is.True, "the flat still has power");
        });
    }

    [Test]
    public async Task OpenOverAWetSensor_Warned_OpenedAfterTheYes()
    {
        Start(start);
        var dry = await Menu.HandleAsync(openValves, CancellationToken.None);
        MegaD1.Set(6, true);
        var wet = await Menu.HandleAsync(openValves, CancellationToken.None);
        await Menu.HandleAsync(wet.Footer.Single(x => x.Text == MenuTexts.Yes).Action, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(dry.Paragraphs, Is.EqualTo(new[] {"Open valves?"}));
            Assert.That(wet.Paragraphs, Is.EqualTo(new[] {MenuTexts.SensorWet, "Open valves?"}));
            Assert.That(Commands, Is.EqualTo(new[] {new MegaDCommand("1", 15, "d")}), "warned, not forbidden");
        });
    }

    [Test]
    public async Task SensorGotWetAfterTheQuestion_AskedAgain_WithTheWarning()
    {
        Start(start);
        var dry = await Menu.HandleAsync(openValves, CancellationToken.None);
        MegaD1.Set(6, true);

        var again = await Menu.HandleAsync(dry.Footer[0].Action, CancellationToken.None);
        var before = Commands.ToList();
        await Menu.HandleAsync(again.Footer[0].Action, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(again.Paragraphs, Does.Contain(MenuTexts.SensorWet));
            Assert.That(before, Is.Empty);
            Assert.That(Commands, Is.EqualTo(new[] {new MegaDCommand("1", 15, "d")}));
        });
    }

    [Test]
    public async Task End_Wet_PersonOpensTheWaterWarned_NotClosedBehindTheirBack()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.Set(6, true);
        var requests = 0;
        factory.Network.BeforeDeviceAnswers = (device, _) =>
        {
            if (device.DeviceId == "1" && Interlocked.Increment(ref requests) == 2)
                MegaD1.IsOffline = true;
            return Task.CompletedTask;
        };
        time.Advance(TimeSpan.FromMinutes(30));
        await AdvanceAsync(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5));
        MegaD1.IsOffline = false;
        var question = await Menu.HandleAsync(openValves, CancellationToken.None);
        await Menu.HandleAsync(question.Footer[0].Action, CancellationToken.None);
        await AdvanceAsync(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(5));

        Assert.That(Commands, Is.EqualTo(new[] {new MegaDCommand("1", 15, "d")}));
    }

    [Test]
    public async Task RealHome_BothBathrooms_OnePulseAtATime()
    {
        // The controller runs one scenario with pauses at a time: the shower waits for the pulse of the guest bathroom.
        House.Real.EnsureAvailable();
        Start(start, house: House.Real);
        var closeShower = new MegaDCommand("1", 16, "d");
        await Menu.HandleAsync(new MenuAction.ChangeCleaning("shower_water", "valve.shower", CleaningChange.HalfHour), CancellationToken.None);
        MegaD1.Set(16, true);
        time.Advance(TimeSpan.FromMinutes(29) + TimeSpan.FromSeconds(55));

        // The guest bathroom leaks, the controller closes it by itself.
        await client.GetAsync("/megad/1?pt=18&cnt=3&mdid=1");
        await OutputAsync("1", 25, true);
        await AdvanceAsync(TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(1));
        var during = Commands.ToList();
        await OutputAsync("1", 25, false);
        await AdvanceAsync(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That(during, Is.Empty);
            Assert.That(Commands, Is.EqualTo(new[] {closeShower}));
        });
    }

    [Test]
    public async Task ControllerDown_ThePageSaysSo_AndThatThePressDidNothing()
    {
        Start(start);
        MegaD2.IsOffline = true;
        var open = new MenuAction.OpenPage("bedroom");
        await Menu.HandleAsync(open, CancellationToken.None);
        var page = await Menu.HandleAsync(open, CancellationToken.None);

        var after = await Menu.HandleAsync(page.Buttons[0].Action, CancellationToken.None);
        var nowOn = await Menu.HandleAsync(new MenuAction.OpenPage("now_on"), CancellationToken.None);

        const string unknown = "⚠️ MegaD-2 does not answer: the state of its devices is not known.";
        Assert.Multiple(() =>
        {
            Assert.That(page.Paragraphs, Is.EqualTo(new[] {unknown}));
            Assert.That(after.Paragraphs, Is.EqualTo(new[] {"⚠️ Bedroom light not switched: MegaD-2 does not answer", unknown}));
            Assert.That(nowOn.Paragraphs, Is.EqualTo(new[] {unknown}));
        });
    }

    [Test]
    public async Task DatabaseUnavailableAtTheStart_SensorCheckedAnyway()
    {
        Start(start, new() {["Storage:DatabasePath"] = data}, x => x.Network.Devices["1"].Set(6, true));

        await WaitUntilAsync(() => Commands.Contains(closeValves), "the valves are closed");
    }

    [Test]
    public async Task End_Wet_OneDryCheckMuchLater_IsAFlicker_StillClosed()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.Set(6, true);
        var requests = 0;
        factory.Network.BeforeDeviceAnswers = (device, _) =>
        {
            if (device.DeviceId == "1" && Interlocked.Increment(ref requests) == 2)
                MegaD1.IsOffline = true;
            return Task.CompletedTask;
        };
        time.Advance(TimeSpan.FromMinutes(30));
        await AdvanceAsync(TimeSpan.FromMinutes(20), TimeSpan.FromSeconds(10));

        // Three reads of one check happen to be dry, then the contact closes again.
        var reads = 0;
        factory.Network.BeforeDeviceAnswers = (device, _) =>
        {
            if (device.DeviceId == "1")
                MegaD1.Set(6, Interlocked.Increment(ref reads) > 5);
            return Task.CompletedTask;
        };
        MegaD1.IsOffline = false;
        await AdvanceAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1));

        Assert.That(Commands, Does.Contain(closeValves));
    }

    [Test]
    public async Task OtherSavedDataBroken_SensorStillChecked()
    {
        Start(start, new() {["Automation:Enabled"] = "true"});
        await CleanAsync(CleaningChange.HalfHour);
        await StopAsync();
        Execute("DROP TABLE DelayedActions");

        Start(start + TimeSpan.FromMinutes(1), new() {["Automation:Enabled"] = "true"}, x => x.Network.Devices["1"].Set(6, true));
        await WaitUntilAsync(() => Commands.Contains(closeValves), "the valves are closed");
        await WaitUntilAsync(() => Sent().Any(x => x.StartsWith("⚠️ Not restored from the database: the automations", StringComparison.Ordinal)), "the owner is told");
    }

    [Test]
    public async Task OpenOverAFlickeringSensor_DryAtTheMoment_Warned([Values] bool cleaned)
    {
        Start(start);
        if (cleaned)
            await CleanAsync(CleaningChange.HalfHour);
        await client.GetAsync(Leak);
        MegaD1.Set(6, false);
        await Task.Delay(200);

        var question = await Menu.HandleAsync(openValves, CancellationToken.None);
        time.Advance(LeakWatch.Flicker);
        var later = await Menu.HandleAsync(openValves, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(question.Paragraphs, Does.Contain(MenuTexts.SensorWet));
            Assert.That(later.Paragraphs, Does.Not.Contain(MenuTexts.SensorWet));
        });
    }

    [Test]
    public async Task OldYes_AsksAgain_NothingSent()
    {
        Start(start);
        var valve = await Menu.HandleAsync(openValves, CancellationToken.None);
        var contactor = await Menu.HandleAsync(new MenuAction.Switch("engineering", "power.main_contactor", SwitchCommand.Off), CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(3));

        var valveAgain = await Menu.HandleAsync(valve.Footer[0].Action, CancellationToken.None);
        var contactorAgain = await Menu.HandleAsync(contactor.Footer[0].Action, CancellationToken.None);
        var before = Commands.ToList();
        await Menu.HandleAsync(contactorAgain.Footer[0].Action, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(valveAgain.Paragraphs, Is.EqualTo(new[] {"Open valves?"}));
            Assert.That(contactorAgain.Paragraphs, Is.EqualTo(new[] {"Turn off?"}));
            Assert.That(before, Is.Empty);
            Assert.That(Commands, Has.Count.EqualTo(1), "the fresh yes works");
            Assert.That(Commands.Single().Value, Is.EqualTo("0"));
        });
    }

    [TestCase(false, "1")]
    [TestCase(true, "0")]
    public async Task ButtonPressedTwiceOnTheSamePage_SetsWhatItShowed(bool isOn, string command)
    {
        Start(start, beforeStart: x => x.Network.Devices["2"].Set(11, isOn));
        var page = await Menu.HandleAsync(new MenuAction.OpenPage("engineering"), CancellationToken.None);
        var heating = page.Buttons.Single(x => x.Text.EndsWith("Floor heating", StringComparison.Ordinal));

        await Menu.HandleAsync(heating.Action, CancellationToken.None);
        await Menu.HandleAsync(heating.Action, CancellationToken.None);

        Assert.That(Commands, Is.EqualTo(new[] {new MegaDCommand("2", 11, command), new MegaDCommand("2", 11, command)}));
    }

    [Test]
    public async Task WetSensorFlickersInThePolls_ToldOnce_NotAfterItsOwnReport()
    {
        Start(start, new() {["Home:StatePollInterval"] = "00:00:10", ["Notifications:HealthEnabled"] = "true"}, x => x.Network.Devices["1"].Set(6, true));
        for (var i = 0; i < 10; i++)
        {
            await AdvanceAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
            MegaD1.Set(6, i % 2 == 1);
        }
        var found = Sent().Count(x => x.StartsWith("🚨 Leak sensor is wet", StringComparison.Ordinal));
        await StopAsync();

        // The controller has reported this one itself.
        Start(start + TimeSpan.FromDays(1), new() {["Home:StatePollInterval"] = "00:00:10", ["Notifications:HealthEnabled"] = "true"}, x => x.Network.Devices["1"].Set(6, false));
        await client.GetAsync(Leak);
        MegaD1.Set(6, true);
        await AdvanceAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(found, Is.EqualTo(1));
            Assert.That(Sent(), Has.None.StartsWith("🚨 Leak sensor is wet"));
        });
    }

    [Test]
    public async Task WetSensorInThePolls_DuringTheCleaning_NotAnAlarm()
    {
        Start(start, new() {["Home:StatePollInterval"] = "00:00:10", ["Notifications:HealthEnabled"] = "true"}, x => x.Network.Devices["1"].Set(6, false));
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.Set(6, true);
        await AdvanceAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));

        Assert.That(Sent(), Has.None.StartsWith("🚨 Leak sensor is wet"));
    }

    [Test]
    public async Task End_Wet_AnswerOfTheControllerLost_ItIsClosing_NoSecondPulse()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.Set(6, true);
        var requests = 0;
        factory.Network.BeforeDeviceAnswers = (device, _) =>
        {
            // The close has got through, its answer has not: the relay of the pulse is on.
            if (device.DeviceId == "1" && Interlocked.Increment(ref requests) == 3)
            {
                MegaD1.Set(13, true);
                throw new HttpRequestException("Connection reset");
            }
            return Task.CompletedTask;
        };
        time.Advance(TimeSpan.FromMinutes(30));
        await AdvanceAsync(TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(1));
        MegaD1.Set(13, false);
        await AdvanceAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(5));

        Assert.That(requests, Is.EqualTo(4), "the sensor, the relays, the close, the relays again");
    }

    [Test]
    public async Task End_Wet_PulseReported_ClosedOnce()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.Set(6, true);
        time.Advance(TimeSpan.FromMinutes(30));
        await WaitUntilAsync(() => Commands.Contains(closeValves), "the close");
        time.Advance(TimeSpan.FromSeconds(26));
        await client.GetAsync("/megad/1?pt=13&mdid=1&v=0");
        await AdvanceAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(5));

        Assert.That(Commands, Is.EqualTo(new[] {closeValves}));
    }

    [Test]
    public async Task End_Wet_CloseDoesNotGetThrough_OwnerToldOnce_ClosedWhenItDoes()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.Set(6, true);
        var requests = 0;
        factory.Network.BeforeDeviceAnswers = (device, _) =>
        {
            if (device.DeviceId == "1" && Interlocked.Increment(ref requests) == 2)
                MegaD1.IsOffline = true;
            return Task.CompletedTask;
        };
        time.Advance(TimeSpan.FromMinutes(30));
        await AdvanceAsync(TimeSpan.FromMinutes(20), TimeSpan.FromSeconds(10));
        var sent = Sent();
        MegaD1.IsOffline = false;
        await AdvanceAsync(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(sent.Count(x => x.StartsWith("💧 Bathroom water: close", StringComparison.Ordinal)), Is.EqualTo(1), "not a message a minute");
            Assert.That(sent, Has.One.Matches<string?>(x => x != null && x.StartsWith("🚨 Bathroom water is NOT closed", StringComparison.Ordinal) && x.EndsWith("the server goes on trying", StringComparison.Ordinal)));
            Assert.That(Commands, Does.Contain(closeValves));
        });
    }

    [Test]
    public async Task NewCleaning_WhileTheOldOneIsChecked_GoesOn()
    {
        Start(start);
        await CleanAsync(CleaningChange.HalfHour);
        MegaD1.IsOffline = true;
        time.Advance(TimeSpan.FromMinutes(30));
        await AdvanceAsync(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(2));
        await CleanAsync(CleaningChange.Hour);
        MegaD1.IsOffline = false;
        MegaD1.Set(6, true);
        await AdvanceAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10));
        var during = await client.GetAsync(Leak);

        Assert.Multiple(() =>
        {
            Assert.That((int)during.StatusCode, Is.EqualTo(200));
            Assert.That(Commands, Is.Empty, "the check of the first cleaning has given way");
        });
    }

    [Test]
    public async Task DatabaseStopsSaving_OwnerToldOnce_AndWhenItSavesAgain()
    {
        Start(start);
        await OutputAsync("1", 7, true);
        await Task.Delay(300);
        Execute("ALTER TABLE EntityStates RENAME TO Away");
        await OutputAsync("1", 7, false);
        await Task.Delay(300);
        await OutputAsync("1", 7, true);
        await Task.Delay(300);
        var failed = Sent();
        Execute("ALTER TABLE Away RENAME TO EntityStates");
        await OutputAsync("1", 7, false);
        await Task.Delay(300);

        Assert.Multiple(() =>
        {
            Assert.That(failed, Has.One.StartsWith("⚠️ The database does not save: "));
            Assert.That(failed, Has.None.StartsWith("✅ The database saves again"));
            Assert.That(Sent(), Has.One.StartsWith("✅ The database saves again"));
        });
    }
}
