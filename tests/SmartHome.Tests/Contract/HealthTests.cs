using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SmartHome.Core.Devices;
using SmartHome.Core.Health;
using SmartHome.Core.Home;
using SmartHome.Tests.Fakes;
using SmartHome.Tests.Infrastructure;
using System.Diagnostics;

namespace SmartHome.Tests.Contract;

/// <summary>
/// The owner is told when a controller stops answering and is back, and how the server started
/// (<c>Notifications:HealthEnabled</c>). On the example flat the valves and the leak sensor are on MegaD-1.
/// </summary>
[NonParallelizable]
public class HealthTests
{
    private const string Started = "🟢 Server started, version ";
    private const string StartedAfterCrash = "⚠️ Server started again, version ";

    private static readonly TimeSpan pollInterval = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset start = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider time = null!;
    private TestLog log = null!;
    private string data = null!;
    private HomeServerFactory factory = null!;

    [SetUp]
    public void SetUp()
    {
        time = new FakeTimeProvider(start);
        data = TempDirectory.Create();
    }

    [TearDown]
    public async Task TearDown()
    {
        await factory.DisposeAsync();
        log.Dispose();
        TempDirectory.Delete(data);
    }

    [Test]
    public async Task ControllerDoesNotAnswer_ReportedOnceAfter30Seconds_ThenBack()
    {
        await StartAsync();
        factory.Network.Devices["1"].IsOffline = true;

        await PollAsync(3);
        var before = Sent();
        await PollAsync(1);
        await factory.Network.Telegram.WaitForCallAsync(x => Text(x).StartsWith("⚠️ MegaD-1"), description: "the outage");
        await PollAsync(12);
        factory.Network.Devices["1"].IsOffline = false;
        await PollAsync(1);
        await factory.Network.Telegram.WaitForCallAsync(x => Text(x).StartsWith("✅"), description: "the end of the outage");

        Assert.Multiple(() =>
        {
            Assert.That(before.Skip(1), Is.Empty, "a short drop is not an outage");
            Assert.That(Sent().Skip(1), Is.EqualTo(new[]
                                                  {
                                                      "⚠️ MegaD-1 does not answer: MegaD 1 is offline. Check its power and network — the leak protection runs on it",
                                                      "✅ MegaD-1 answers again, after 3 min",
                                                  }));
            Assert.That(log.Records.Count(x => x.Level == LogLevel.Error), Is.EqualTo(1), "the log is not filled with the same error");
        });
    }

    /// <summary> Nobody watches the log: what went wrong, and that it is over, must be found by the level alone. </summary>
    [Test]
    public async Task Log_TheProblemAndItsEndAreWarnings_AQuietHourHasALine()
    {
        await StartAsync();
        factory.Network.Devices["2"].IsOffline = true;
        await PollAsync(5);
        factory.Network.Devices["2"].IsOffline = false;
        await PollAsync(1);
        await WaitUntilAsync(() => Warnings().Any(x => x.Contains("✅ MegaD-2 answers again")), "the end in the log");
        time.Advance(TimeSpan.FromHours(1));
        await WaitUntilAsync(() => log.Records.Any(x => x.Text.StartsWith("Alive")), "a sign of life");

        Assert.That(Warnings(), Has.Some.Contains("⚠️ MegaD-2 does not answer"));

        List<string> Warnings() => log.Records.Where(x => x.Level >= LogLevel.Warning).Select(x => x.Text).ToList();
    }

    [Test]
    public async Task ShortDrop_NotReported()
    {
        await StartAsync();

        for (var i = 0; i < 4; i++)
        {
            factory.Network.Devices["2"].IsOffline = true;
            await PollAsync(2);
            factory.Network.Devices["2"].IsOffline = false;
            await PollAsync(1);
        }

        Assert.That(Sent().Skip(1), Is.Empty);
    }

    [Test]
    public async Task ControllerHangs_TimeoutIsAnError_NotACancellation()
    {
        await StartAsync(new Dictionary<string, string?> {["MegaD:RequestTimeout"] = "00:00:00.050"});
        factory.Network.BeforeDeviceAnswers = (device, cancellationToken) => device.DeviceId == "2" ? Task.Delay(Timeout.Infinite, cancellationToken) : Task.CompletedTask;

        await PollAsync(4);
        await factory.Network.Telegram.WaitForCallAsync(x => Text(x).StartsWith("⚠️ MegaD-2"), description: "the outage");
        using var client = factory.CreateClient();
        // The left bedroom switch toggles a light of MegaD-2 whatever the readings say.
        await client.GetAsync("/megad/2?pt=1&click=1");
        await factory.Network.Telegram.WaitForCallAsync(x => Text(x).Contains("failed"), description: "the failed command");

        Assert.Multiple(() =>
        {
            Assert.That(Sent(), Has.Some.EqualTo("⚠️ MegaD-2 does not answer: no answer in 0.1 s. Check its power and network"), "no leak protection on this one");
            Assert.That(Sent(), Has.Some.EndsWith("— ⚠️ failed: no answer in 0.1 s"));
            Assert.That(log.Records.Where(x => x.Text.Contains("no answer in")).Select(x => x.Level), Has.Some.EqualTo(LogLevel.Error).And.None.EqualTo(LogLevel.Debug));
        });
    }

    [Test]
    public async Task ControllerAnswersGarbage_AsIfItDoesNotAnswer()
    {
        await StartAsync();
        factory.Network.Devices["2"].Garbage = "<html>Unauthorized</html>";

        await PollAsync(4);

        var outage = await factory.Network.Telegram.WaitForCallAsync(x => Text(x).StartsWith("⚠️ MegaD-2"), description: "the outage");
        Assert.That(Text(outage), Does.StartWith("⚠️ MegaD-2 does not answer: an unexpected answer: 1 ports of "));
    }

    [Test]
    public async Task ControllerDown_PressesDoNotWaitForIt()
    {
        await StartAsync(new Dictionary<string, string?> {["MegaD:RequestTimeout"] = "00:00:01"});
        // The bathroom rules read both controllers; the second one has no power: requests to it hang.
        factory.Network.BeforeDeviceAnswers = (device, cancellationToken) => device.DeviceId == "2" ? Task.Delay(Timeout.Infinite, cancellationToken) : Task.CompletedTask;
        for (var i = 0; i < 5; i++)
        {
            time.Advance(pollInterval);
            await Task.Delay(1200);
        }
        await factory.Network.Telegram.WaitForCallAsync(x => Text(x).StartsWith("⚠️ MegaD-2"), description: "the outage");
        var gateway = factory.Services.GetRequiredService<IDeviceGateway>();
        var entities = factory.Services.GetRequiredService<HomeModel>().Entities;
        var requests = factory.Network.DeviceRequests;

        var answers = Enumerable.Range(0, 4).Select(_ => gateway.ReadAsync(entities, CancellationToken.None, skipUnavailable: true));
        var started = Stopwatch.StartNew();
        await Task.WhenAll(answers);

        Assert.Multiple(() =>
        {
            Assert.That(started.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)), "one of them at most waits for the dead controller, not one after another");
            Assert.That(factory.Network.DeviceRequests - requests, Is.LessThanOrEqualTo(5));
        });
    }

    [Test]
    public async Task Disabled_AsMaster_OutageOnlyInTheLog()
    {
        await StartAsync(new Dictionary<string, string?> {["Notifications:HealthEnabled"] = "false"}, waitForStart: false);
        factory.Network.Devices["1"].IsOffline = true;

        await PollAsync(6);
        factory.Network.Devices["1"].IsOffline = false;
        await PollAsync(1);
        await Task.Delay(200);

        Assert.Multiple(() =>
        {
            Assert.That(Sent(), Is.Empty);
            Assert.That(log.Records, Has.Some.Matches<(LogLevel Level, string Text)>(x => x.Level == LogLevel.Error && x.Text.Contains("MegaD-1 does not answer")));
        });
    }

    [Test]
    public async Task Start_NormalStop_DowntimeReported()
    {
        await StartAsync();
        var first = Sent().Single();
        await factory.DisposeAsync();

        time.Advance(TimeSpan.FromMinutes(7));
        await StartAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(Started + AppVersion.Current));
            Assert.That(Sent().Single(), Is.EqualTo(Started + AppVersion.Current + ", was down 7 min"));
            Assert.That(AppVersion.Current, Does.Match(@"^\d+\.\d+\.\d+(\+[0-9a-f]{7})?$"));
        });
    }

    [Test]
    public async Task Crash_Reported_CrashLoopOnceInTenMinutes()
    {
        await StartAsync();
        await CrashAsync();

        await StartAsync();
        var crashed = Sent().Single();

        for (var i = 0; i < 3; i++)
        {
            time.Advance(TimeSpan.FromSeconds(10));
            await CrashAsync();
            await StartAsync(waitForStart: false);
            await Task.Delay(200);
            Assert.That(Sent(), Is.Empty, "the next starts of a crash loop are not reported");
        }

        await CrashAsync();
        time.Advance(ServerRunService.CrashReportInterval);
        await StartAsync();

        Assert.Multiple(() =>
        {
            Assert.That(crashed, Is.EqualTo($"{StartedAfterCrash}{AppVersion.Current}: the previous run did not stop normally (a crash or a power cut)"));
            Assert.That(Sent().Single(), Does.EndWith("(a crash or a power cut), 4 times since the last message"));
        });
    }

    [Test]
    public async Task TwoPowerCutsInARow_BothReported()
    {
        await StartAsync();
        await CrashAsync();
        await StartAsync();

        // The power is back for five minutes and drops again: not a crash loop.
        time.Advance(TimeSpan.FromMinutes(5));
        await CrashAsync();
        await StartAsync();

        Assert.That(Sent().Single(), Does.StartWith(StartedAfterCrash));
    }

    [Test]
    public async Task DatabaseUnavailable_StartStillReported()
    {
        // A directory in place of the database file.
        Directory.CreateDirectory(Path.Combine(data, "home.db"));

        await StartAsync();
        await factory.Network.Telegram.WaitForCallAsync(x => Text(x).StartsWith("⚠️ Database unavailable"), description: "the warning");

        Assert.That(Sent(), Has.One.EqualTo(Started + AppVersion.Current));
    }

    [Test]
    public async Task Secrets_NotInTheLog()
    {
        await StartAsync(new Dictionary<string, string?> {["Logging:LogLevel:Default"] = "Trace"});
        factory.Network.Devices["1"].IsOffline = true;
        await PollAsync(2);
        factory.Network.Telegram.IsOffline = true;
        using var client = factory.CreateClient();
        await client.GetAsync("/megad/1?pt=1&click=1");
        await WaitUntilAsync(() => factory.Network.Telegram.FailedCalls > 0, "a failed message");
        await Task.Delay(200);

        Assert.Multiple(() =>
        {
            Assert.That(log.Records, Is.Not.Empty);
            Assert.That(log.Records.Where(x => x.Text.Contains("TEST-TOKEN")), Is.Empty, "the token of the bot");
            Assert.That(log.Records.Where(x => x.Text.Contains(House.TestPassword)), Is.Empty, "the password of the controllers");
        });
    }

    private async Task StartAsync(Dictionary<string, string?>? settings = null, bool waitForStart = true)
    {
        var all = new Dictionary<string, string?>
                  {
                      ["Notifications:HealthEnabled"] = "true",
                      ["Home:StatePollInterval"] = pollInterval.ToString(),
                      ["Storage:DatabasePath"] = Path.Combine(data, "home.db"),
                  };
        foreach (var (key, value) in settings ?? [])
            all[key] = value;

        log = new TestLog();
        factory = new HomeServerFactory(House.Example, all, services => services.AddSingleton<TimeProvider>(time).AddSingleton<ILoggerProvider>(log));
        await factory.WaitForBotAsync();
        await WaitUntilAsync(() => factory.Network.Devices.Values.All(x => x.StatusRequests > 0), "the first poll");
        if (waitForStart)
            await factory.Network.Telegram.WaitForCallAsync(x => Text(x).Contains("Server started"), description: "the start");
    }

    /// <summary> As left by a power cut: stopped, but the record of the run is still open. </summary>
    private async Task CrashAsync()
    {
        await factory.DisposeAsync();

        await using var connection = new SqliteConnection($"Data Source={Path.Combine(data, "home.db")};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Settings SET Value = json_set(Value, '$.StoppedAt', NULL) WHERE Key = 'server_run'";
        Assert.That(await command.ExecuteNonQueryAsync(), Is.EqualTo(1));
    }

    /// <summary> Every poll is waited for: the last controller is read last, its readings and failures are both counted. </summary>
    private async Task PollAsync(int times)
    {
        for (var i = 0; i < times; i++)
        {
            var polls = Polls;
            time.Advance(pollInterval);
            await WaitUntilAsync(() => Polls > polls, "a poll");
            await Task.Delay(100);
        }
    }

    private int Polls => factory.Network.DeviceRequests;

    private List<string> Sent() => factory.Network.Telegram.Calls.Where(x => x.Method == "sendMessage").Select(Text).ToList();

    private static string Text(TelegramCall call) => call.Body["text"]?.GetValue<string>() ?? "";

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (timeout.IsCancellationRequested)
                Assert.Fail($"Timed out waiting: {what}");
            await Task.Delay(20, CancellationToken.None);
        }
    }
}
