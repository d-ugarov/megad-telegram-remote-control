using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartHome.Core.Common;
using SmartHome.Core.Storage;
using System.Threading.Channels;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Core.Meters;

/// <summary>
/// The readings go to the storage in the order they changed, by one writer: an entered reading is never overwritten by an
/// older count waiting in the queue. On stop the queue is written out before the host goes down.
/// </summary>
public sealed class MeterPersistence(IHomeStorage storage, ILogger<MeterPersistence> logger) : BackgroundService
{
    private readonly Channel<Write> queue = Channel.CreateUnbounded<Write>(new UnboundedChannelOptions {SingleReader = true});

    /// <summary> Completes when written; never throws. </summary>
    public Task<OperationResult> SaveAsync(StoredMeter meter, IReadOnlyList<StoredMeterDay> days)
    {
        var write = new Write(meter, days, new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!queue.Writer.TryWrite(write))
            write.Done.TrySetResult(OperationResult.Failed(T($"the server is stopping")));

        return write.Done.Task;
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Writer.TryComplete();
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Not the stopping token: the queue is written out until StopAsync completes it.
        await foreach (var (meter, days, done) in queue.Reader.ReadAllAsync(CancellationToken.None))
            done.TrySetResult(await InvokeOperations.InvokeAsync(logger, $"Save the reading of {meter.EntityId}", () => storage.SaveMeterAsync(meter, days, CancellationToken.None)));
    }

    private sealed record Write(StoredMeter Meter, IReadOnlyList<StoredMeterDay> Days, TaskCompletionSource<OperationResult> Done);
}
