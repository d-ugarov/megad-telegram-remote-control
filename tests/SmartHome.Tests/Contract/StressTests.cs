using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SmartHome.Core.Automations;
using SmartHome.Core.Entities;
using SmartHome.Core.Home;
using SmartHome.Core.Menu;
using SmartHome.Core.Meters;
using SmartHome.Core.State;
using SmartHome.Core.Valves;
using SmartHome.Tests.Fakes;
using SmartHome.Tests.Infrastructure;
using System.Collections.Concurrent;

namespace SmartHome.Tests.Contract;

/// <summary>
/// Random events against the example flat - presses, outputs switched by the controllers, polls, a slow
/// and a failing controller, menu presses, a cleaning, pulses of a meter - and what must hold whatever the order.
/// </summary>
[NonParallelizable]
public class StressTests
{
    private static readonly DateTimeOffset start = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);

    [TestCase(1, 20)]
    [TestCase(2, 20)]
    public async Task RandomEvents_InvariantsHold(int seed, int seconds)
    {
        var time = new FakeTimeProvider(start);
        var log = new TestLog();
        var settings = new Dictionary<string, string?>
        {
            ["Automation:Enabled"] = "true",
            ["Automation:SchedulesEnabled"] = "true",
            ["Cleaning:Enabled"] = "true",
            ["Meters:Enabled"] = "true",
            ["Home:StatePollInterval"] = "00:00:10",
        };
        await using var factory = new HomeServerFactory(House.Example, settings, services =>
        {
            services.AddSingleton<TimeProvider>(time);
            services.AddLogging(x => x.AddProvider(log));
        });
        using var client = factory.CreateClient();
        var megaD1 = factory.Network.Devices["1"];
        var megaD2 = factory.Network.Devices["2"];
        megaD2.SetCounter(2, 100);
        megaD1.Set(6, false);

        var home = factory.Services.GetRequiredService<HomeModel>();
        var state = factory.Services.GetRequiredService<HomeState>();
        var engine = factory.Services.GetRequiredService<AutomationEngine>();
        var menu = factory.Services.GetRequiredService<MenuService>();
        var meters = factory.Services.GetRequiredService<MeterService>();
        var cleaning = factory.Services.GetRequiredService<CleaningService>();
        var valve = home.FindEntity("valve.bathroom")!;
        var cold = home.FindEntity("meter.bathroom_cold_water")!;
        var violations = new ConcurrentQueue<string>();

        await PassAsync(time, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(10));
        Assert.That(await meters.EnterAsync(cold, 100m, CancellationToken.None), Is.EqualTo(EntryResult.Saved));
        var counter = 100;
        var hallLight = megaD1.IsOn(7);
        var hallPresses = 0;

        // The controllers are slow now and then; MegaD-2 loses its network for a while.
        var slow = new Random(seed);
        factory.Network.BeforeDeviceAnswers = (device, ct) =>
        {
            int pause;
            lock (slow)
                pause = slow.Next(device.DeviceId == "2" ? 3 : 10) == 0 ? slow.Next(1, 60) : 0;
            return pause == 0 ? Task.CompletedTask : Task.Delay(pause, ct);
        };

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var events = 0;

        async Task WorkerAsync(int number)
        {
            var random = new Random(seed * 100 + number);
            while (!stop.IsCancellationRequested)
            {
                Interlocked.Increment(ref events);
                try
                {
                    switch (random.Next(14))
                    {
                        case 0 or 1:
                            // The hall switch toggles the hall light: only this worker presses it, so every press is one toggle.
                            if (number == 0)
                            {
                                var answer = (int)(await client.GetAsync("/megad/1?pt=0&click=1")).StatusCode;
                                if (answer != 200)
                                    violations.Enqueue($"the hall switch was answered {answer}");
                                hallPresses++;
                            }
                            break;
                        case 2:
                            await PressAsync($"/megad/1?pt={random.Next(1, 5)}{Press(random)}");
                            break;
                        case 3:
                            await PressAsync($"/megad/2?pt={random.Next(0, 2)}{Press(random)}");
                            break;
                        case 4:
                        {
                            // A person at a switch whose controller acts itself: the output changes, the controller reports it.
                            var port = random.Next(8, 12);
                            var on = random.Next(2) == 0;
                            megaD1.Set(port, on);
                            await PressAsync($"/megad/1?pt={port}&mdid=1&v={(on ? 1 : 0)}");
                            break;
                        }
                        case 5:
                        {
                            // The main contactor has no rules and is not switched from the menu here: only this worker switches it (MegaD-1 is read first, then the poll waits for MegaD-2).
                            var port = new[] {7, 8, 9, 10, 12}[random.Next(5)];
                            var on = random.Next(2) == 0;
                            if (number == 2)
                            {
                                megaD1.Set(14, on);
                                await PressAsync($"/megad/1?pt=14&mdid=1&v={(on ? 1 : 0)}");
                                await Task.Delay(40);
                                var known = (state.Get("power.main_contactor")?.Value as OnOffValue)?.State;
                                if (known != (on ? OnOff.On : OnOff.Off))
                                    violations.Enqueue($"the main contactor was switched {(on ? "on" : "off")} and reported, 40 ms later the server thinks {known}");
                                break;
                            }

                            megaD2.Set(port, on);
                            await PressAsync($"/megad/2?pt={port}&mdid=1&v={(on ? 1 : 0)}");
                            break;
                        }
                        case 6:
                            megaD2.IsOffline = random.Next(3) == 0;
                            break;
                        case 7:
                            await menu.HandleAsync(new MenuAction.OpenPage(new[] {"now_on", "bathroom", "engineering", "kitchen"}[random.Next(4)]), CancellationToken.None);
                            break;
                        case 8:
                            await menu.HandleAsync(new MenuAction.Switch("kitchen", random.Next(2) == 0 ? "light.kitchen" : "light.kitchen_apron",
                                                                         random.Next(2) == 0 ? SwitchCommand.On : SwitchCommand.Off), CancellationToken.None);
                            break;
                        case 9:
                            if (number == 2)
                                megaD2.SetCounter(2, Interlocked.Add(ref counter, 2));
                            break;
                        case 10:
                            if (number == 1)
                            {
                                await menu.HandleAsync(new MenuAction.ChangeCleaning("bathroom_water", "valve.bathroom",
                                                                                     random.Next(3) == 0 ? CleaningChange.End : CleaningChange.HalfHour), CancellationToken.None);
                            }
                            break;
                        case 11:
                        {
                            // The leak sensor fires: held back only during a cleaning.
                            var before = cleaning.UntilOf(valve);
                            var answer = (int)(await client.GetAsync("/megad/1?pt=6&cnt=1")).StatusCode;
                            var after = cleaning.UntilOf(valve);
                            if (before == null && after == null && answer != 204)
                                violations.Enqueue($"no cleaning, but the leak sensor was answered {answer}");
                            if (before != null && before == after && answer != 200)
                                violations.Enqueue($"a cleaning until {before:T}, but the leak sensor was answered {answer}");
                            break;
                        }
                        case 12:
                            await engine.SetVacationAsync(random.Next(2) == 0 ? new DateOnly(2026, 10, 20) : null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
                            break;
                        default:
                            await Task.Delay(random.Next(1, 10));
                            break;
                    }
                }
                catch (Exception e)
                {
                    violations.Enqueue($"worker {number}: {e.GetType().Name}: {e.Message}");
                }
            }
        }

        async Task PressAsync(string url)
        {
            var answer = (int)(await client.GetAsync(url)).StatusCode;
            if (answer is not (200 or 204))
                violations.Enqueue($"{url} was answered {answer}");
        }

        async Task ClockAsync()
        {
            var random = new Random(seed + 7);
            while (!stop.IsCancellationRequested)
            {
                time.Advance(TimeSpan.FromMilliseconds(random.Next(50, 1500)));
                await Task.Delay(5);
            }
        }

        await Task.WhenAll(Task.Run(() => WorkerAsync(0)), Task.Run(() => WorkerAsync(1)), Task.Run(() => WorkerAsync(2)), Task.Run(ClockAsync));

        // Everything answers again; a quiet minute.
        megaD2.IsOffline = false;
        factory.Network.BeforeDeviceAnswers = null;
        megaD1.Set(6, false);
        await menu.HandleAsync(new MenuAction.ChangeCleaning("bathroom_water", "valve.bathroom", CleaningChange.End), CancellationToken.None);
        await PassAsync(time, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(1));

        // The automations are alive.
        await engine.SetVacationAsync(null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        await PassAsync(time, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5));

        var pending = engine.Pending;
        foreach (var entity in home.Entities.Where(x => x.Type == EntityType.Switch))
        {
            var known = (state.Get(entity.Id)?.Value as OnOffValue)?.State;
            var real = RealState(factory, entity.Id);
            if (real != null && known != real)
                violations.Enqueue($"{entity.Id}: the server thinks {known}, the relay is {real}");

            var hasAutoOff = pending.Any(x => x.Key == DelayedAction.AutoOffKey(entity) || x.Key == DelayedAction.RetryKey(entity));
            if (entity.AutoOffAfter != null && real == OnOff.On && !hasAutoOff)
                violations.Enqueue($"{entity.Id} is on and has no auto-off: it stays on for ever");
            if (entity.AutoOffAfter != null && real == OnOff.Off && pending.Any(x => x.Key == DelayedAction.AutoOffKey(entity)))
                violations.Enqueue($"{entity.Id} is off, but its auto-off is still scheduled");
        }

        var group = (state.Get("group.bathroom_light")?.Value as OnOffValue)?.State;
        var groupReal = megaD1.IsOn(10) || megaD2.IsOn(12) ? OnOff.On : OnOff.Off;
        if (group != groupReal)
            violations.Enqueue($"group.bathroom_light: the server thinks {group}, the lights are {groupReal}");

        var reading = meters.ReadingOf(cold).Value;
        var expected = 100m + (counter - 100) * 0.005m;
        if (reading != expected)
            violations.Enqueue($"the cold water meter: {reading}, by the pulses {expected}");

        if (megaD1.IsOn(7) != (hallLight ^ (hallPresses % 2 == 1)))
            violations.Enqueue($"the hall light: {hallPresses} presses of its switch, each answered 200, but the light is {(megaD1.IsOn(7) ? "on" : "off")} (was {(hallLight ? "on" : "off")})");

        if ((int)(await client.GetAsync("/megad/1?pt=6&cnt=1")).StatusCode != 204)
            violations.Enqueue("the cleaning was ended, but the leak sensor is still held back");

        var errors = log.Records.Where(x => x.Level >= LogLevel.Error)
                        .Select(x => x.Text.Split('\n')[0])
                        .Where(x => !x.Contains("does not answer", StringComparison.Ordinal) && !x.Contains("is offline", StringComparison.Ordinal))
                        .GroupBy(x => x.Length > 110 ? x[..110] : x)
                        .Select(x => $"{x.Count()}x {x.Key}")
                        .ToList();

        TestContext.Out.WriteLine($"seed {seed}: {events} events, {hallPresses} presses of the hall switch, counter {counter}, {factory.Network.Commands.Count} commands, clock {time.GetUtcNow():T}");
        Assert.Multiple(() =>
        {
            Assert.That(events, Is.GreaterThan(500));
            Assert.That(violations.Distinct().Take(25), Is.Empty, $"{violations.Count} violations");
            Assert.That(errors, Is.Empty, "errors in the log, other than a controller that does not answer");
        });
    }

    private static string Press(Random random) => new[] {"", "&click=1", "&click=2", "&m=2", "&m=1"}[random.Next(5)];

    /// <summary> The relay of a switch of the example flat, by its port in devices.json. </summary>
    private static OnOff? RealState(HomeServerFactory factory, string entityId)
    {
        (string Device, int Port)? relay = entityId switch
        {
            "light.hall" => ("1", 7),
            "light.kitchen" => ("1", 8),
            "light.kitchen_apron" => ("1", 9),
            "light.bathroom" => ("1", 10),
            "fan.bathroom" => ("1", 11),
            "power.main_contactor" => ("1", 14),
            "light.living_room_chandelier" => ("2", 7),
            "light.living_room_spots" => ("2", 8),
            "light.bedroom" => ("2", 9),
            "light.bedroom_night" => ("2", 10),
            "heater.floor" => ("2", 11),
            "light.bathroom_mirror" => ("2", 12),
            _ => null,
        };

        return relay is var (device, port) ? factory.Network.Devices[device].IsOn(port) ? OnOff.On : OnOff.Off : null;
    }

    private static async Task PassAsync(FakeTimeProvider time, TimeSpan total, TimeSpan step)
    {
        for (var passed = TimeSpan.Zero; passed < total; passed += step)
        {
            time.Advance(step);
            await Task.Delay(15);
        }

        await Task.Delay(300);
    }
}
