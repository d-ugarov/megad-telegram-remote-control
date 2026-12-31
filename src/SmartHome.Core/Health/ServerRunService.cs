using Microsoft.Extensions.Logging;
using SmartHome.Core.Common;
using SmartHome.Core.Events;
using SmartHome.Core.Storage;
using System.Text.Json;

namespace SmartHome.Core.Health;

/// <summary>
/// Tells the owner that the server has started and how the previous run ended. systemd brings a crashed server back in
/// seconds: without this nobody would know. Every run leaves a record in the storage, a normal stop closes it; a record still
/// open at the next start is a crash or a power cut. Called by <see cref="HomeStartup"/>.
/// </summary>
public sealed class ServerRunService(IHomeStorage storage, HomeEventBus events, TimeProvider timeProvider, ILogger<ServerRunService> logger)
{
    /// <summary> A server that crashes on every start is reported once in this time, with the number of the restarts. </summary>
    public static readonly TimeSpan CrashReportInterval = TimeSpan.FromMinutes(10);

    /// <summary> A run shorter than this is a crash loop; two power cuts in a row are told both. </summary>
    private static readonly TimeSpan loopRun = TimeSpan.FromMinutes(1);

    private const string Key = "server_run";

    private Run? current;
    private bool isCrashReported;

    /// <param name="storageAvailable"> False - nothing is known about the previous run. </param>
    public async Task StartedAsync(bool storageAvailable, CancellationToken cancellationToken)
    {
        var started = new ServerStarted(AppVersion.Current, Downtime: null, Crashes: 0);

        if (storageAvailable)
        {
            var result = await InvokeOperations.InvokeAsync(logger, "Save the start of the server", () => RecordStartAsync(cancellationToken));
            if (result.IsSuccess)
                started = result.Data;
        }

        logger.LogInformation("Server started, version {Version}", AppVersion.Current);
        if (started != null)
            events.Publish(started);
    }

    /// <summary>
    /// The host is up, so the message is on its way. Not earlier: a server that fails while starting (the port is taken) does
    /// not send anything, and its crashes go on being counted.
    /// </summary>
    public async Task HostStartedAsync(CancellationToken cancellationToken)
    {
        if (current is not { } run || !isCrashReported)
            return;

        current = run with {CrashReportedAt = timeProvider.GetUtcNow(), Crashes = 0};
        await InvokeOperations.InvokeAsync(logger, "Save the report of the crash", () => SaveAsync(current, cancellationToken));
    }

    public async Task StoppedAsync(CancellationToken cancellationToken)
    {
        if (current is { } run)
            await InvokeOperations.InvokeAsync(logger, "Save the stop of the server", () => SaveAsync(run with {StoppedAt = timeProvider.GetUtcNow()}, cancellationToken));
    }

    /// <returns> Null - one more crash of a server that keeps crashing, not reported. </returns>
    private async Task<ServerStarted?> RecordStartAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var previous = Parse(await storage.LoadSettingAsync(Key, cancellationToken));
        var crashes = previous is {StoppedAt: null} ? previous.Crashes + 1 : 0;

        if (crashes > 0)
            logger.LogWarning("The previous run, started {Started:u}, did not stop normally", previous!.StartedAt);

        // Only the crashes of a loop are held back, a crash after a normal start is reported at once. A clock set back is not a
        // reason to keep silent.
        var isReported = crashes == 0 || previous!.CrashReportedAt is not { } reported || now - reported >= CrashReportInterval || now < reported ||
                         now - previous.StartedAt >= loopRun;

        var run = new Run(now, StoppedAt: null, crashes == 0 ? null : previous!.CrashReportedAt, crashes);
        await SaveAsync(run, cancellationToken);
        current = run;
        isCrashReported = isReported && crashes > 0;

        return isReported ? new ServerStarted(AppVersion.Current, now - previous?.StoppedAt, crashes) : null;
    }

    private Task SaveAsync(Run run, CancellationToken cancellationToken) => storage.SaveSettingAsync(Key, JsonSerializer.Serialize(run), cancellationToken);

    private Run? Parse(string? text)
    {
        if (text == null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<Run>(text);
        }
        catch (JsonException e)
        {
            logger.LogWarning("The record of the previous run is not readable: {Error}", e.Message);
            return null;
        }
    }

    /// <param name="StoppedAt"> Null - still running, or did not stop normally. </param>
    /// <param name="CrashReportedAt"> The last crash the owner was told about; null - none since the last normal start. </param>
    /// <param name="Crashes"> Restarts after a crash since then. </param>
    private sealed record Run(DateTimeOffset StartedAt, DateTimeOffset? StoppedAt, DateTimeOffset? CrashReportedAt, int Crashes);
}
