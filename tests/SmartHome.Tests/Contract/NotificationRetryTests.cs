using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SmartHome.Tests.Fakes;
using SmartHome.Tests.Infrastructure;

namespace SmartHome.Tests.Contract;

/// <summary>
/// Telegram or the proxy is down for a while: the leak protection and the state of the server still get to the owner, the
/// rest is sent once, as in <c>master</c>.
/// </summary>
[NonParallelizable]
public class NotificationRetryTests
{
    private const string Leak = "/megad/1?pt=15";
    private const string LeakText = "MegaD-1: hardware input, pt=15";
    private const string Click = "/megad/1?pt=0&click=1";

    private FakeTimeProvider time = null!;
    private HomeServerFactory factory = null!;
    private HttpClient client = null!;

    private FakeTelegramApi Telegram => factory.Network.Telegram;

    [SetUp]
    public async Task SetUp()
    {
        time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        factory = new HomeServerFactory(House.Example, new Dictionary<string, string?> {["Telegram:SendTimeout"] = "00:00:03"}, testServices: x => x.AddSingleton<TimeProvider>(time));
        client = factory.CreateClient();
        await factory.WaitForBotAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        client.Dispose();
        await factory.DisposeAsync();
    }

    [Test]
    public async Task Outage_LeakDeliveredLate_WithItsTime_ClickLost()
    {
        Telegram.IsOffline = true;
        await client.GetAsync(Click);
        await client.GetAsync(Leak);
        // The click, its command and the leak, then the leak again and again.
        await AdvanceUntilAsync(() => Telegram.FailedCalls >= 6);

        Telegram.IsOffline = false;
        await AdvanceUntilAsync(() => Sent().Count > 0);
        await client.GetAsync("/megad/2?st=1");
        await Telegram.WaitForCallAsync(x => Text(x) == "🔄 MegaD-2 restarted", description: "the next notification");

        // The house of the example lives by the time of London, summer time: an hour ahead of UTC.
        Assert.That(Sent(), Is.EqualTo(new[] {$"{LeakText}\n\n🕒 13:00, delivered late", "🔄 MegaD-2 restarted"}));
    }

    [Test]
    public async Task Outage_LeaksWaitInOrder_AllDelivered()
    {
        Telegram.IsOffline = true;
        await client.GetAsync(Leak);
        await AdvanceUntilAsync(() => Telegram.FailedCalls >= 2);
        await client.GetAsync("/megad/1?st=1");
        await client.GetAsync("/megad/2?st=1");
        await Task.Delay(200);

        Telegram.IsOffline = false;
        await AdvanceUntilAsync(() => Sent().Count >= 3);

        Assert.That(Sent().Select(x => x.Split('\n')[0]), Is.EqualTo(new[] {LeakText, "🔄 MegaD-1 restarted", "🔄 MegaD-2 restarted"}));
    }

    [Test]
    public async Task Rejected_NotSentAgain_NextOnesGo()
    {
        Telegram.RejectSend = x => x["text"]!.GetValue<string>() == LeakText ? "Bad Request: message is broken" : null;

        await client.GetAsync(Leak);
        await client.GetAsync("/megad/2?st=1");
        await Telegram.WaitForCallAsync(x => Text(x) == "🔄 MegaD-2 restarted", description: "the next notification");
        for (var i = 0; i < 10; i++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(20);
        }

        Assert.That(Sent(), Is.EqualTo(new[] {LeakText, "🔄 MegaD-2 restarted"}), "one attempt each");
    }

    [Test]
    public async Task OutageOverADay_GivenUp_ServerGoesOn()
    {
        Telegram.IsOffline = true;
        await client.GetAsync(Leak);
        await AdvanceUntilAsync(() => Telegram.FailedCalls >= 2);
        var failed = Telegram.FailedCalls;
        time.Advance(TimeSpan.FromHours(25));
        await AdvanceUntilAsync(() => Telegram.FailedCalls > failed);
        failed = Telegram.FailedCalls;

        for (var i = 0; i < 10; i++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(20);
        }

        Assert.That(Telegram.FailedCalls, Is.LessThanOrEqualTo(failed + 1), "no attempts after a day");
        Telegram.IsOffline = false;
        await client.GetAsync("/megad/2?st=1");
        await AdvanceUntilAsync(() => Sent().Count > 0);
        Assert.That(Sent().Single(), Does.StartWith("🔄 MegaD-2 restarted"));
    }

    [Test]
    public async Task TelegramHangs_LeakDoesNotWaitBehindAClick_SentAgainWhenItIsBack()
    {
        Telegram.BeforeSend = (_, cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
        await client.GetAsync(Click);
        await Task.Delay(200);
        await client.GetAsync(Leak);
        await Telegram.WaitForCallAsync(x => Text(x) == LeakText, timeout: TimeSpan.FromSeconds(1.5), description: "the leak is tried at once");

        await Task.Delay(TimeSpan.FromSeconds(3.5));
        Telegram.BeforeSend = null;
        Telegram.ClearCalls();
        await AdvanceUntilAsync(() => Sent().Count > 0 && Sent().Any(x => x.StartsWith(LeakText, StringComparison.Ordinal)));

        Assert.That(Sent(), Has.One.StartsWith($"{LeakText}\n\n🕒 13:00, delivered late"));
    }

    [Test]
    public async Task OrdinaryMessageFails_ImportantOnesStillInOrder()
    {
        // The first restart is on its way for a while, the click fails meanwhile, then the second restart.
        var held = new TaskCompletionSource();
        Telegram.BeforeSend = (body, cancellationToken) => body["text"]!.GetValue<string>() switch
        {
            "🔄 MegaD-1 restarted" => held.Task.WaitAsync(cancellationToken),
            var text when text.StartsWith("🔄", StringComparison.Ordinal) => Task.CompletedTask,
            _ => throw new HttpRequestException("Connection reset"),
        };
        await client.GetAsync("/megad/1?st=1");
        await client.GetAsync(Click);
        await Task.Delay(300);
        await client.GetAsync("/megad/2?st=1");
        for (var i = 0; i < 10; i++)
        {
            time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(20);
        }
        var second = Sent().Count(x => x.StartsWith("🔄 MegaD-2", StringComparison.Ordinal));
        held.SetResult();
        await AdvanceUntilAsync(() => Sent().Any(x => x.StartsWith("🔄 MegaD-2", StringComparison.Ordinal)));

        Assert.That(second, Is.Zero, "not ahead of the first one");
    }

    private List<string> Sent() => Telegram.Calls.Where(x => x.Method == "sendMessage").Select(Text).ToList();

    private static string Text(TelegramCall call) => call.Body["text"]?.GetValue<string>() ?? "";

    /// <summary> The pauses between the attempts go by the clock of the test. </summary>
    private async Task AdvanceUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(20);
        }

        Assert.That(condition(), Is.True, "timed out");
    }
}
