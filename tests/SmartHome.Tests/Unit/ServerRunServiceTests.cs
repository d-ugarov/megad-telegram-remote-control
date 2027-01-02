using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using SmartHome.Core.Events;
using SmartHome.Core.Health;
using SmartHome.Core.Storage;

namespace SmartHome.Tests.Unit;

/// <summary> A server that fails while starting never gets to send a message: its crashes are not taken for reported. </summary>
public class ServerRunServiceTests
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
    private readonly IHomeStorage storage = Substitute.For<IHomeStorage>();
    private string? saved;

    [Test]
    public async Task CrashesWhileStarting_AllCountedWhenTheServerIsUp()
    {
        storage.LoadSettingAsync(default!, default).ReturnsForAnyArgs(_ => saved);
        storage.SaveSettingAsync(default!, default, default).ReturnsForAnyArgs(x =>
        {
            saved = x.ArgAt<string?>(1);
            return Task.CompletedTask;
        });
        await StartAsync(hostStarts: true);

        // The port is taken by the old server: five starts in a row do not get to the end.
        for (var i = 0; i < 5; i++)
            await StartAsync(hostStarts: false);
        var up = await StartAsync(hostStarts: true);
        var again = await StartAsync(hostStarts: true);

        Assert.Multiple(() =>
        {
            Assert.That(up?.Crashes, Is.EqualTo(6));
            Assert.That(again, Is.Null, "reported just now");
        });
    }

    /// <summary> Never stopped normally. </summary>
    private async Task<ServerStarted?> StartAsync(bool hostStarts)
    {
        time.Advance(TimeSpan.FromSeconds(10));
        var events = new HomeEventBus();
        var service = new ServerRunService(storage, events, time, NullLogger<ServerRunService>.Instance);
        await service.StartedAsync(storageAvailable: true, CancellationToken.None);
        if (hostStarts)
            await service.HostStartedAsync(CancellationToken.None);

        return events.TryTake() as ServerStarted;
    }
}
