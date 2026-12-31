using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SmartHome.Core.Automations;
using SmartHome.Core.Home;
using SmartHome.Tests.Fakes;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Contract;

/// <summary> The clock of the machine is corrected on the way. The example flat: the floor heating goes on at 21:00 (London, BST). </summary>
[NonParallelizable]
public class ClockTests
{
    private static readonly DateTimeOffset start = new(2026, 10, 10, 13, 0, 0, TimeSpan.FromHours(1));
    private static readonly MegaDCommand heatingOn = new("2", 11, "1");

    private JumpingClock clock = null!;
    private HomeServerFactory factory = null!;
    private HttpClient client = null!;
    private string data = null!;

    private AutomationEngine Engine => factory.Services.GetRequiredService<AutomationEngine>();

    [SetUp]
    public void SetUp() => data = TempDirectory.Create();

    [TearDown]
    public async Task TearDown()
    {
        await StopAsync();
        TempDirectory.Delete(data);
    }

    [Test]
    public async Task ClockBehindAtStart_ThenCorrectedForward_MissedRunDoneOnce()
    {
        // After a power cut the clock goes on from where it stopped (13:00); the network corrects it to 22:30.
        clock = new JumpingClock(start);
        Start();
        await ArmedAsync();
        clock.Offset = TimeSpan.FromHours(9.5);

        await PassAsync(TimeSpan.FromMinutes(5));

        Assert.That(factory.Network.Commands, Is.EqualTo(new[] {heatingOn}));
    }

    [Test]
    public async Task RunMovedEarlier_Done_NotRepeatedAtItsTime([Values] bool restarted)
    {
        clock = new JumpingClock(start);
        Start();
        await ArmedAsync();
        var rule = factory.Services.GetRequiredService<HomeModel>().FindAutomation("floor_heating")!.Rules[0];
        var run = (DelayedWork.Run)Engine.NextRun(rule)!.Work;
        await Engine.ChangeRunAsync(rule, run.Time, RunChange.EarlierHour, CancellationToken.None);
        await PassAsync(TimeSpan.FromHours(7) + TimeSpan.FromMinutes(5));
        var early = factory.Network.Commands.ToList();
        if (restarted)
        {
            await StopAsync();
            clock = new JumpingClock(clock.GetUtcNow());
            Start();
            await ArmedAsync();
        }

        // A person turns it off at 20:05: the schedule must not turn it on again at 21:00.
        factory.Network.Reset();
        factory.Network.Devices["2"].Set(11, false);
        await PassAsync(TimeSpan.FromHours(2));

        Assert.Multiple(() =>
        {
            Assert.That(early, Is.EqualTo(new[] {heatingOn}), "at 20:00");
            Assert.That(factory.Network.Commands, Is.Empty);
        });
    }

    [Test]
    public async Task RunDone_ClockSetBack_Restarted_NotRepeated()
    {
        clock = new JumpingClock(start);
        Start();
        await ArmedAsync();
        await PassAsync(TimeSpan.FromHours(8) + TimeSpan.FromMinutes(5));
        var done = factory.Network.Commands.ToList();
        await StopAsync();

        // The clock was an hour ahead: it is 20:05, a person has turned the heating off, 21:00 comes once more.
        clock = new JumpingClock(start + TimeSpan.FromHours(7) + TimeSpan.FromMinutes(5));
        Start();
        await ArmedAsync();
        await PassAsync(TimeSpan.FromHours(2));

        Assert.Multiple(() =>
        {
            Assert.That(done, Is.EqualTo(new[] {heatingOn}));
            Assert.That(factory.Network.Commands, Is.Empty);
        });
    }

    [TestCase(0)]
    [TestCase(-1)]
    public async Task ClockSetBackDuringAnOutage_OutageStillReported(int hoursBack)
    {
        clock = new JumpingClock(start);
        Start(new Dictionary<string, string?> {["Home:StatePollInterval"] = "00:00:10", ["Notifications:HealthEnabled"] = "true"});
        await factory.WaitForBotAsync();
        await PassAsync(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(10));

        factory.Network.Devices["1"].IsOffline = true;
        await PassAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        clock.Offset = TimeSpan.FromHours(hoursBack);
        await PassAsync(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10));

        await factory.Network.Telegram.WaitForCallAsync(x => x.Method == "sendMessage" && x.Body["text"]!.GetValue<string>().StartsWith("⚠️ MegaD-1 does not answer", StringComparison.Ordinal),
                                                        description: "the outage");
    }

    private void Start(Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>
                  {
                      ["Automation:Enabled"] = "true",
                      ["Automation:SchedulesEnabled"] = "true",
                      ["Storage:DatabasePath"] = Path.Combine(data, "home.db"),
                  };
        foreach (var (key, value) in settings ?? [])
            all[key] = value;

        var time = clock;
        factory = new HomeServerFactory(House.Example, all, services => services.AddSingleton<TimeProvider>(time));
        factory.Network.Devices["2"].Set(11, false);
        client = factory.CreateClient();
    }

    private async Task StopAsync()
    {
        client.Dispose();
        await factory.DisposeAsync();
    }

    private async Task ArmedAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (Engine.Pending.Count(x => x.Work is DelayedWork.Run) != 5)
            await Task.Delay(20, timeout.Token);
    }

    /// <summary> The time passes step by step: the loops wake up, look at the clock and wait again. </summary>
    private async Task PassAsync(TimeSpan time, TimeSpan? step = null)
    {
        var by = step ?? TimeSpan.FromMinutes(1);
        for (var passed = TimeSpan.Zero; passed < time; passed += by)
        {
            clock.Inner.Advance(by);
            await Task.Delay(10);
        }

        await Task.Delay(300);
    }
}
